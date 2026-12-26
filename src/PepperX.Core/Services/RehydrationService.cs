namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Threading;
    using System.Threading.Tasks;
    using System.IO;
    using System.Linq;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;
    using PepperX.Core.Storage;
    using PepperX.Core.Storage.Format;
    using PepperX.Core.Storage.Manifest;
    using PepperX.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// Reconciles the metadata database with raw extent storage. Verify reports drift only; Repair and
    /// Rebuild add database rows for extents present in storage, remove rows whose backing file is gone, and
    /// recompute container counters. No file is ever deleted (D37): files no row names that cannot be adopted
    /// (expired, or conflicting with a newer row) are kept and reported as unreferenced. On an empty database, Rebuild is a full reconstruction from storage.
    /// In Durable mode, version 2 extents are snapshots of structured values: a missing value is restored
    /// with its member rows as of the snapshot, a structured row without a snapshot file is kept (its member
    /// rows are the truth) and marked for a new snapshot, and stale snapshots are reported.
    /// </summary>
    public sealed partial class RehydrationService
    {
        #region Private-Members

        private readonly string _Header = "[RehydrationService] ";
        private readonly IMetadataDatabaseDriver _Db;
        private readonly IExtentStorageDriver _Storage;
        private readonly LoggingModule? _Logging;
        private const int _StaleDriftLimit = 100;
        private const int _MaxUnreferencedLocations = 1000;
        private readonly ExtentReclaimer _Reclaimer;
        private readonly HashSet<string> _AllocatedObjectIds = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _RestoredRows = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _RecordedKeys = new Dictionary<string, string>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the rehydration service.
        /// </summary>
        /// <param name="db">Metadata database driver.</param>
        /// <param name="storage">Extent storage driver.</param>
        /// <param name="logging">Optional logging module.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public RehydrationService(IMetadataDatabaseDriver db, IExtentStorageDriver storage, LoggingModule? logging = null)
        {
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _Storage = storage ?? throw new ArgumentNullException(nameof(storage));
            _Logging = logging;
            _Reclaimer = new ExtentReclaimer(db, storage, logging);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Run a rehydration in the requested mode.
        /// </summary>
        /// <param name="mode">Reconciliation mode.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A report describing what was found and changed.</returns>
        public async Task<RehydrationReport> RehydrateAsync(RehydrationModeEnum mode, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("rehydration.run", ActivityKind.Internal);
            __act?.SetTag("pepperx.mode", mode.ToString());
            bool __ok = true;
            try
            {
                Stopwatch stopwatch = Stopwatch.StartNew();
                RehydrationReport report = new RehydrationReport { Mode = mode };
                bool mutate = mode != RehydrationModeEnum.Verify;

                Dictionary<string, long> targetCount = new Dictionary<string, long>();
                Dictionary<string, long> targetBytes = new Dictionary<string, long>();
                HashSet<string> counted = new HashSet<string>(StringComparer.Ordinal);
                Dictionary<string, RehydrationRestored> restored = new Dictionary<string, RehydrationRestored>(StringComparer.Ordinal);

                // Where the files are comes first: with storage nodes, the database says that too.
                StorageRebuildResult found = await _Storage.RebuildAsync(mutate, token).ConfigureAwait(false);
                report.Drift.AddRange(found.Problems);
                report.UnreferencedFiles += found.Incomplete;
                foreach (StorageRebuildExtent extent in found.Found)
                {
                    report.Drift.Add("Extent " + extent.ExtentId + " present on storage nodes but missing from database.");
                    AddUnreferenced(report, extent.Location, extent.SizeBytes);
                }

                IReadOnlyList<ContainerManifest> manifests = await _Storage.ReadAllContainerManifestsAsync(token).ConfigureAwait(false);
                report.ContainersDiscovered = manifests.Count;
                Dictionary<string, List<RehydrationVersionFile>> versionFiles = new Dictionary<string, List<RehydrationVersionFile>>(StringComparer.Ordinal);
                Dictionary<string, bool> versioned = new Dictionary<string, bool>(StringComparer.Ordinal);
                Dictionary<string, List<RehydrationVersionFile>> structuredFiles = new Dictionary<string, List<RehydrationVersionFile>>(StringComparer.Ordinal);
                Dictionary<string, RehydrationVersionFile> dataFiles = new Dictionary<string, RehydrationVersionFile>(StringComparer.Ordinal);
                _AllocatedObjectIds.Clear();
                _RestoredRows.Clear();
                _RecordedKeys.Clear();
                if (mutate) await ReadRecordedKeysAsync(report, token).ConfigureAwait(false);
                foreach (ContainerManifest manifest in manifests)
                {
                    await EnsureContainerAsync(manifest.Id, manifest.Name, manifest.Tags, manifest.Cache, manifest.RespDatabaseIndex, manifest.MultipartUploadExpiryDays, manifest.DefaultTtlSeconds, manifest, mutate, report, token).ConfigureAwait(false);
                    if (mutate) await RestoreVersioningAsync(manifest, token).ConfigureAwait(false);
                    if (mutate) await ProtectionRestorer.RestoreAsync(_Db, manifest, report.Drift, token).ConfigureAwait(false);
                    if (!targetCount.ContainsKey(manifest.Id)) { targetCount[manifest.Id] = 0; targetBytes[manifest.Id] = 0; }
                }

                foreach (FunctionLibraryManifest functions in await _Storage.ReadAllFunctionManifestsAsync(report.Drift, token).ConfigureAwait(false))
                {
                    report.FunctionLibrariesDiscovered += functions.Libraries.Count;
                    if (mutate && _Db.Functions != null && await _Db.Functions.RebuildAsync(functions, token).ConfigureAwait(false)) report.FunctionLibrariesRestored += functions.Libraries.Count;
                }

                await foreach (string stored in _Storage.EnumerateExtentLocationsAsync(token).ConfigureAwait(false))
                {
                    string location = stored;
                    token.ThrowIfCancellationRequested();
                    ExtentHeader header;
                    try
                    {
                        header = await _Storage.ReadHeaderAsync(location, token).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        // One that was deleted since it was listed is no fault. A live row without a file is.
                        if (ex is FileNotFoundException && (await _Db.Extents.ReadByIdAsync(_Storage.ExtentIdOf(location), token).ConfigureAwait(false))?.State != ExtentStateEnum.Active) continue;
                        report.Drift.Add("Unreadable extent at " + location + ": " + ex.Message);
                        continue;
                    }

                    // Only a row says which container a location of the storage nodes is in. Without one, the header does.
                    if (location.StartsWith('/')) location = header.ContainerId + location;
                    report.ExtentsDiscovered++;
                    Extent? existing = await _Db.Extents.ReadByIdAsync(header.ExtentId, token).ConfigureAwait(false);

                    // FP1.5: a data extent is no object; only a manifest record places it (after the scan).
                    if (header.Role == ExtentRoleEnum.Piece)
                    {
                        if (existing == null) dataFiles[header.ExtentId] = new RehydrationVersionFile(header, location, null);
                        continue;
                    }

                    // A file a row names (retained for a backup, a snapshot, an intent, or a deleted value the janitor has
                    // yet to remove) is accounted for, and is not a live object to count.
                    if (existing != null && existing.State != ExtentStateEnum.Active)
                    {
                        continue;
                    }

                    // The current expiry is the sidecar's when the expiry was changed after the write (or the object
                    // was deleted while a backup kept its file), otherwise the one stamped in the header. An extent
                    // the database does not know whose expiry has passed is not resurrected. Its file is kept and
                    // reported (D37): a missing row never proves a file is garbage.
                    DateTime? expiresUtc = header.ExpiresUtc;
                    ExtentExpiryRecord? sidecar = await _Storage.ReadExpiryRecordAsync(location, token).ConfigureAwait(false);
                    if (sidecar != null) expiresUtc = sidecar.ExpiresUtc;

                    if (existing == null && expiresUtc.HasValue && expiresUtc.Value <= DateTime.UtcNow)
                    {
                        report.ExpiredRemoved++;
                        AddUnreferenced(report, location, header.SizeBytes);
                        if (!mutate)
                        {
                            report.Drift.Add("Extent " + header.ExtentId + " (" + RedisKeyCodec.Display(header.Key) + ") is in storage but expired at " + expiresUtc.Value.ToString("o") + "; it is not restored and its file is kept.");
                        }
                        continue;
                    }

                    await EnsureContainerAsync(header.ContainerId, header.ContainerName, null, null, null, null, null, null, mutate, report, token).ConfigureAwait(false);

                    if (header.ValueType != ValueTypeEnum.String)
                    {
                        if (existing == null && mutate && !String.IsNullOrEmpty(header.VersionId) && await IsVersionedAsync(header.ContainerId, versioned, token).ConfigureAwait(false))
                        {
                            // D10, V25: a versioned key's structured snapshots without rows are weighed together after
                            // the scan, so only its newest is rebuilt (see RehydrateStructuredVersionsAsync).
                            string group = header.ContainerId + "\n" + header.Key;
                            List<RehydrationVersionFile>? files;
                            if (!structuredFiles.TryGetValue(group, out files))
                            {
                                files = new List<RehydrationVersionFile>();
                                structuredFiles[group] = files;
                            }
                            files.Add(new RehydrationVersionFile(header, location, expiresUtc));
                            continue;
                        }
                        await RehydrateStructuredAsync(location, header, existing, expiresUtc, mutate, report, targetCount, targetBytes, counted, restored, token).ConfigureAwait(false);
                        continue;
                    }

                    if (existing == null && mutate && await IsVersionedAsync(header.ContainerId, versioned, token).ConfigureAwait(false))
                    {
                        // V5.4: in a versioned container the files of a key are rebuilt together, in version order,
                        // after every file is known.
                        string group = header.ContainerId + "\n" + header.Key;
                        List<RehydrationVersionFile>? files;
                        if (!versionFiles.TryGetValue(group, out files))
                        {
                            files = new List<RehydrationVersionFile>();
                            versionFiles[group] = files;
                        }
                        files.Add(new RehydrationVersionFile(header, location, expiresUtc));
                        continue;
                    }

                    if (existing == null)
                    {
                        if (mutate)
                        {
                            ApplyRecordedKey(header, report);
                            Extent rebuilt = BuildExtent(header, location);
                            rebuilt.ExpiresUtc = expiresUtc;
                            try
                            {
                                await GiveWayAsync(header, restored, report, targetCount, targetBytes, counted, token).ConfigureAwait(false);
                                await _Db.Extents.CreateAsync(rebuilt, token).ConfigureAwait(false);
                                report.RowsAdded++;
                                restored[rebuilt.Id] = new RehydrationRestored(header, location, null, header.SizeBytes);
                                _RestoredRows.Add(rebuilt.Id);
                            }
                            catch (Exception ex) when (ex is not OperationCanceledException)
                            {
                                // Typically a newer row for the same key (a database restored from an older copy, or
                                // a key rewritten since): the database wins and the file is kept and reported.
                                report.Drift.Add("Extent " + header.ExtentId + " (" + RedisKeyCodec.Display(header.Key) + ") could not be restored: " + ex.Message + " Its file is kept.");
                                AddUnreferenced(report, location, header.SizeBytes);
                                continue;
                            }
                        }
                        else
                        {
                            report.Drift.Add("Extent " + header.ExtentId + " (" + RedisKeyCodec.Display(header.Key) + ") present in storage but missing from database.");
                            AddUnreferenced(report, location, header.SizeBytes);
                        }
                    }

                    if (!targetCount.ContainsKey(header.ContainerId)) { targetCount[header.ContainerId] = 0; targetBytes[header.ContainerId] = 0; }
                    targetCount[header.ContainerId] += 1;
                    targetBytes[header.ContainerId] += header.SizeBytes;
                    counted.Add(header.ExtentId);
                }

                foreach (List<RehydrationVersionFile> files in versionFiles.Values)
                {
                    token.ThrowIfCancellationRequested();
                    await RebuildVersionsAsync(files, report, targetCount, targetBytes, counted, token).ConfigureAwait(false);
                }

                foreach (List<RehydrationVersionFile> files in structuredFiles.Values)
                {
                    token.ThrowIfCancellationRequested();
                    await RehydrateStructuredVersionsAsync(files, report, targetCount, targetBytes, counted, restored, token).ConfigureAwait(false);
                }

                // FP1.5: inline content, piece lists, and attribute changes come back from the manifest records, over what the
                // headers said; then object IDs are made unique and the sequence moved past them.
                ManifestState state = await RestoreManifestsAsync(dataFiles, versioned, mutate, report, targetCount, targetBytes, counted, token).ConfigureAwait(false);
                if (mutate && _Db.Manifests != null) report.ObjectIdsRepaired += await _Db.Manifests.RepairObjectIdsAsync(_AllocatedObjectIds, token).ConfigureAwait(false);
                await ApplyManifestRenamesAsync(state.Keys.Values, mutate, report, token).ConfigureAwait(false);
                await ApplyManifestLinksAsync(state.Links.Values, mutate, report, token).ConfigureAwait(false);
                if (_Db.Manifests != null)
                {
                    foreach (Extent linked in await _Db.Manifests.FindMissingLinksAsync(mutate, token).ConfigureAwait(false))
                    {
                        report.Drift.Add("Object " + linked.ObjectId + " (" + RedisKeyCodec.Display(linked.Key) + ") had " + linked.Posix!.LinkCount +
                            " names (hard links) and came back with fewer: the manifests do not have the others. Restore a backup or snapshot to bring them back.");
                    }
                }

                // SN8: snapshots come back once the live objects are, so a file a live object has is shared with them
                // and a file only snapshots hold (marked as deleted when it stopped being live) gets a Retained row.
                if (mutate) await RegisterSnapshotsAsync(report, token).ConfigureAwait(false);
                await RemoveOrphansAsync(mutate, report, targetCount, targetBytes, counted, token).ConfigureAwait(false);
                await ReportStaleSnapshotsAsync(report, token).ConfigureAwait(false);
                await ReconcileCountersAsync(targetCount, targetBytes, mutate, report, token).ConfigureAwait(false);
                if (mutate && _Db.Shards != null)
                {
                    // Nothing names these, so they are files without a row, which an operator can list and purge.
                    foreach (string[] batch in report.UnreferencedExtentIds.Chunk(1000)) await _Db.Shards.ForgetAsync(batch, false, token).ConfigureAwait(false);
                }

                stopwatch.Stop();
                report.DurationMs = stopwatch.Elapsed.TotalMilliseconds;
                report.Success = true;
                _Logging?.Info(_Header + "rehydration (" + mode + ") complete: +" + report.RowsAdded + " -" + report.RowsRemoved + " expired:" + report.ExpiredRemoved + " unreferenced:" + report.UnreferencedFiles + " in " + report.DurationMs.ToString("F0") + "ms");
                return report;
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordRehydration(mode.ToString(), Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        #endregion

        #region Private-Methods

        private async Task EnsureContainerAsync(string containerId, string containerName, Dictionary<string, string>? tags, ContainerCacheSettings? cache, int? respIndex, int? multipartExpiryDays, long? defaultTtlSeconds, ContainerManifest? manifest, bool mutate, RehydrationReport report, CancellationToken token)
        {
            Container? existing = await _Db.Containers.ReadByIdAsync(containerId, token).ConfigureAwait(false);
            if (existing != null)
            {
                if (mutate && tags != null) await _Db.Containers.UpdateTagsAsync(containerId, tags, token).ConfigureAwait(false);
                if (mutate && cache != null) await _Db.Containers.UpdateCacheSettingsAsync(containerId, cache, token).ConfigureAwait(false);
                if (mutate && respIndex.HasValue) await RestoreRespIndexAsync(containerId, containerName, respIndex.Value, report, token).ConfigureAwait(false);
                if (mutate && multipartExpiryDays.HasValue) await _Db.Containers.UpdateMultipartExpiryAsync(containerId, multipartExpiryDays, token).ConfigureAwait(false);
                if (mutate && defaultTtlSeconds.HasValue) await _Db.Containers.UpdateDefaultTtlAsync(containerId, defaultTtlSeconds, token).ConfigureAwait(false);
                return;
            }

            if (!mutate)
            {
                report.Drift.Add("Container " + containerName + " (" + containerId + ") present in storage but missing from database.");
                return;
            }

            if (!Container.IsValidName(containerName))
            {
                report.Drift.Add("Container " + containerId + " has an invalid name in storage: '" + containerName + "'.");
                return;
            }

            Container container = new Container { Id = containerId, Name = containerName };
            if (tags != null) container.Tags = tags;
            if (cache != null) container.Cache = cache;
            if (respIndex.HasValue) container.RespDatabaseIndex = respIndex.Value;
            if (multipartExpiryDays.HasValue) container.MultipartUploadExpiryDays = multipartExpiryDays;
            if (defaultTtlSeconds.HasValue) container.DefaultTtlSeconds = defaultTtlSeconds;
            manifest?.ApplyFileSettings(container);
            try
            {
                await _Db.Containers.CreateAsync(container, token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // A RESP-index collision must not sink the whole container: retry without the index and note
                // the drift, so the container is still recreated (just not addressable over RESP by index).
                if (respIndex.HasValue)
                {
                    report.Drift.Add("RESP database index " + respIndex.Value + " for container " + containerName + " could not be restored (" + ex.Message + "); recreating without it.");
                    container.RespDatabaseIndex = null;
                    try
                    {
                        await _Db.Containers.CreateAsync(container, token).ConfigureAwait(false);
                    }
                    catch (Exception inner)
                    {
                        report.Drift.Add("Could not recreate container " + containerName + ": " + inner.Message);
                    }
                }
                else
                {
                    report.Drift.Add("Could not recreate container " + containerName + ": " + ex.Message);
                }
            }
        }

        private async Task RestoreVersioningAsync(ContainerManifest manifest, CancellationToken token)
        {
            // V5.3: a container whose database row lost its versioning state gets the manifest's back.
            Container? container = await _Db.Containers.ReadByIdAsync(manifest.Id, token).ConfigureAwait(false);
            if (container == null) return;
            if (container.VersioningState == ContainerVersioningStateEnum.Unversioned && manifest.VersioningState != ContainerVersioningStateEnum.Unversioned)
                await _Db.Containers.UpdateVersioningAsync(manifest.Id, manifest.VersioningState, token).ConfigureAwait(false);
            bool hasRetention = container.NoncurrentVersionExpirationDays.HasValue || container.NewerNoncurrentVersions.HasValue || container.ExpiredObjectDeleteMarkerCleanup;
            if (!hasRetention && (manifest.NoncurrentVersionExpirationDays.HasValue || manifest.NewerNoncurrentVersions.HasValue || manifest.ExpiredObjectDeleteMarkerCleanup))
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

        private async Task<bool> IsVersionedAsync(string containerId, Dictionary<string, bool> cache, CancellationToken token)
        {
            bool known;
            if (cache.TryGetValue(containerId, out known)) return known;
            Container? container = await _Db.Containers.ReadByIdAsync(containerId, token).ConfigureAwait(false);
            known = container != null && container.IsVersioned;
            cache[containerId] = known;
            return known;
        }

        private async Task RebuildVersionsAsync(List<RehydrationVersionFile> files, RehydrationReport report, Dictionary<string, long> targetCount, Dictionary<string, long> targetBytes, HashSet<string> counted, CancellationToken token)
        {
            // Oldest first. Files do not carry the version order, so the order of the extent IDs stands in for it: they begin with the
            // time at which the file was written. A version restored from a backup keeps the creation time it had.
            files.Sort((a, b) => String.CompareOrdinal(a.Header.ExtentId, b.Header.ExtentId));

            string containerId = files[0].Header.ContainerId;
            string key = files[0].Header.Key;
            List<Extent> versions = new List<Extent>();
            for (int i = 0; i < files.Count; i++)
            {
                Extent rebuilt = BuildExtent(files[i].Header, files[i].Location);
                rebuilt.ExpiresUtc = files[i].ExpiresUtc;
                rebuilt.VersionId = String.IsNullOrEmpty(files[i].Header.VersionId) ? Constants.NullVersionId : files[i].Header.VersionId!;
                // Noncurrent since the next newer version was written. That one can be a restored version with an earlier creation time:
                // then from now on, so that retention does not remove this one too early.
                if (i + 1 < files.Count)
                {
                    DateTime next = files[i + 1].Header.CreatedUtc;
                    rebuilt.NoncurrentSinceUtc = next >= files[i].Header.CreatedUtc ? next : DateTime.UtcNow;
                }
                versions.Add(rebuilt);
            }

            Extent? current = await _Db.Extents.ReadActiveAsync(containerId, key, token).ConfigureAwait(false);
            if (current == null)
            {
                // No current version in the database: the newest file becomes current again.
                Extent newest = versions[versions.Count - 1];
                versions.RemoveAt(versions.Count - 1);
                try
                {
                    await _Db.Extents.CreateAsync(newest, token).ConfigureAwait(false);
                    report.RowsAdded++;
                    counted.Add(newest.Id);
                    _RestoredRows.Add(newest.Id);
                    AddTarget(targetCount, targetBytes, containerId, newest.SizeBytes);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    report.Drift.Add("Extent " + newest.Id + " (" + RedisKeyCodec.Display(key) + ") could not be restored: " + ex.Message + " Its file is kept.");
                    AddUnreferenced(report, newest.StorageLocation, newest.SizeBytes);
                }
            }
            else if (versions.Count > 0)
            {
                // The database's current version stays current; every rebuilt file is older.
                DateTime since = current.CreatedUtc;
                Extent last = versions[versions.Count - 1];
                if (!last.NoncurrentSinceUtc.HasValue) last.NoncurrentSinceUtc = since;
            }

            if (versions.Count == 0) return;
            try
            {
                report.RowsAdded += await _Db.Extents.RestoreNoncurrentVersionsAsync(containerId, key, versions, token).ConfigureAwait(false);
                _Logging?.Debug(_Header + versions.Count + " noncurrent version(s) of " + RedisKeyCodec.Display(key) + " rebuilt from storage (delete markers have no file and cannot be rebuilt)");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                report.Drift.Add("Noncurrent versions of " + RedisKeyCodec.Display(key) + " could not be restored: " + ex.Message + " Their files are kept.");
                foreach (Extent version in versions) AddUnreferenced(report, version.StorageLocation, version.SizeBytes);
            }
        }

        private async Task RestoreRespIndexAsync(string containerId, string containerName, int respIndex, RehydrationReport report, CancellationToken token)
        {
            try
            {
                await _Db.Containers.UpdateRespDatabaseIndexAsync(containerId, respIndex, token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                report.Drift.Add("RESP database index " + respIndex + " for container " + containerName + " could not be restored: " + ex.Message);
            }
        }

        /// <summary>
        /// The row-less structured snapshots of one key in a versioned container (D10, V25). Noncurrent structured
        /// versions are not rebuilt by rehydrate (as delete markers are not): a snapshot file cannot tell a noncurrent
        /// version from a current value, so only the newest snapshot (highest change counter, then creation time) is
        /// rebuilt as the key's current value, and only when the key has no current value in the database; the others
        /// are reported and their files kept. Backups taken with IncludeVersions are what preserve a structured key's
        /// history.
        /// </summary>
        private async Task RehydrateStructuredVersionsAsync(List<RehydrationVersionFile> files, RehydrationReport report, Dictionary<string, long> targetCount, Dictionary<string, long> targetBytes, HashSet<string> counted, Dictionary<string, RehydrationRestored> restored, CancellationToken token)
        {
            files.Sort((a, b) =>
            {
                int byVersion = b.Header.Version.CompareTo(a.Header.Version);
                return byVersion != 0 ? byVersion : b.Header.CreatedUtc.CompareTo(a.Header.CreatedUtc);
            });

            RehydrationVersionFile newest = files[0];
            Extent? current = await _Db.Extents.ReadActiveAsync(newest.Header.ContainerId, newest.Header.Key, token).ConfigureAwait(false);
            int skippedFrom = 1;
            if (current != null) skippedFrom = 0;
            else await RehydrateStructuredAsync(newest.Location, newest.Header, null, newest.ExpiresUtc, true, report, targetCount, targetBytes, counted, restored, token).ConfigureAwait(false);

            for (int i = skippedFrom; i < files.Count; i++)
            {
                RehydrationVersionFile skipped = files[i];
                report.Drift.Add("Snapshot " + skipped.Header.ExtentId + " of " + RedisKeyCodec.Display(skipped.Header.Key) + " (version " + skipped.Header.VersionId + ") is an older or noncurrent structured version; noncurrent structured versions are not rehydrated, so its file is kept and reported.");
                AddUnreferenced(report, skipped.Location, skipped.Header.SizeBytes);
            }
        }

        private async Task RehydrateStructuredAsync(string location, ExtentHeader header, Extent? existing, DateTime? expiresUtc, bool mutate, RehydrationReport report, Dictionary<string, long> targetCount, Dictionary<string, long> targetBytes, HashSet<string> counted, Dictionary<string, RehydrationRestored> restored, CancellationToken token)
        {
            IStructuredValueMethods? values = _Db.StructuredValues;

            if (existing != null)
            {
                // The member rows are the truth; the snapshot only matters if they are lost. Count the row as it is.
                if (existing.State == ExtentStateEnum.Active && counted.Add(existing.Id)) AddTarget(targetCount, targetBytes, existing.ContainerId, existing.SizeBytes);
                return;
            }

            // One extent per snapshot (D37): the file is named after the snapshot, and its header names the live
            // value. A snapshot of a value the database still has is an older one nothing references.
            string liveId = String.IsNullOrEmpty(header.SourceExtentId) ? header.ExtentId : header.SourceExtentId;
            if (!String.Equals(liveId, header.ExtentId, StringComparison.Ordinal))
            {
                Extent? live = await _Db.Extents.ReadByIdAsync(liveId, token).ConfigureAwait(false);
                if (live != null && mutate && restored.TryGetValue(liveId, out RehydrationRestored? earlier) && header.Version > earlier.Header.Version)
                {
                    // Two snapshots of one value, the older found first: the newer one replaces it.
                    await WithdrawAsync(liveId, earlier, restored, report, targetCount, targetBytes, counted, token).ConfigureAwait(false);
                    live = null;
                }
                if (live != null)
                {
                    if (live.State == ExtentStateEnum.Active && counted.Add(live.Id)) AddTarget(targetCount, targetBytes, live.ContainerId, live.SizeBytes);
                    report.Drift.Add("Snapshot " + header.ExtentId + " of " + RedisKeyCodec.Display(header.Key) + " has no row; the value is in the database, so the file is kept and reported.");
                    AddUnreferenced(report, location, header.SizeBytes);
                    return;
                }
            }

            if (values == null)
            {
                report.Drift.Add("Extent " + header.ExtentId + " (" + RedisKeyCodec.Display(header.Key) + ") is a " + header.ValueType + " snapshot; this database driver has no member tables to restore it into.");
                return;
            }

            if (!mutate)
            {
                AddTarget(targetCount, targetBytes, header.ContainerId, header.MemberBytes);
                report.Drift.Add("Structured value " + liveId + " (" + RedisKeyCodec.Display(header.Key) + ", " + header.ValueType + ") present in storage but missing from database.");
                AddUnreferenced(report, location, header.SizeBytes);
                return;
            }

            ValueEnvelope value;
            try
            {
                byte[] payload;
                await using (ExtentPayloadStream stream = await _Storage.OpenReadAsync(location, true, token).ConfigureAwait(false))
                using (MemoryStream ms = new MemoryStream())
                {
                    await stream.CopyToAsync(ms, token).ConfigureAwait(false);
                    payload = ms.ToArray();
                }
                value = ValueSnapshotCodec.Decode(payload);
                if (value.ValueType != header.ValueType) throw new InvalidDataException("snapshot holds a " + value.ValueType + ", header says " + header.ValueType);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                report.Drift.Add("Snapshot " + header.ExtentId + " (" + RedisKeyCodec.Display(header.Key) + ") could not be decoded: " + ex.Message);
                AddUnreferenced(report, location, header.SizeBytes);
                return;
            }

            Extent rebuilt = BuildExtent(header, location);
            rebuilt.Id = liveId;
            rebuilt.ExpiresUtc = expiresUtc;
            try
            {
                await GiveWayAsync(header, restored, report, targetCount, targetBytes, counted, token).ConfigureAwait(false);
                Extent row = await values.RestoreAsync(rebuilt, value, token).ConfigureAwait(false);
                counted.Add(row.Id);
                AddTarget(targetCount, targetBytes, row.ContainerId, row.SizeBytes);
                restored[row.Id] = new RehydrationRestored(header, location, String.Equals(liveId, header.ExtentId, StringComparison.Ordinal) ? null : header.ExtentId, row.SizeBytes);
                report.RowsAdded++;
                report.StructuredRestored++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                report.Drift.Add("Structured value " + liveId + " (" + RedisKeyCodec.Display(header.Key) + ") could not be restored: " + ex.Message + " Its file is kept.");
                AddUnreferenced(report, location, header.SizeBytes);
                return;
            }

            // Give the snapshot file its own row again, as the restored value's current snapshot.
            IBackupMethods? backups = _Db.Backups;
            if (backups != null && !String.Equals(liveId, header.ExtentId, StringComparison.Ordinal))
            {
                try
                {
                    Extent intent = new Extent
                    {
                        Id = header.ExtentId,
                        ContainerId = header.ContainerId,
                        Key = header.Key,
                        State = ExtentStateEnum.Pending,
                        StorageDriver = _Storage.Type,
                        StorageLocation = location,
                        ValueType = header.ValueType,
                        Version = rebuilt.Version,
                        SourceExtentId = liveId
                    };
                    await _Db.Extents.RecordPendingAsync(intent, token).ConfigureAwait(false);
                    ExtentWriteResult written = new ExtentWriteResult(header.SizeBytes, header.Sha256 ?? String.Empty, header.Md5 ?? String.Empty, location);
                    SnapshotRecordResult recorded = await backups.RecordSnapshotAsync(liveId, rebuilt.Version, header.ExtentId, written, null, token).ConfigureAwait(false);
                    if (!recorded.Current) report.Drift.Add("Snapshot " + header.ExtentId + " of " + RedisKeyCodec.Display(header.Key) + " could not be recorded as current; the value is marked for a new snapshot.");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    report.Drift.Add("Snapshot " + header.ExtentId + " of " + RedisKeyCodec.Display(header.Key) + " could not be recorded: " + ex.Message);
                }
            }
        }

        /// <summary>
        /// Make way for a value about to be restored. Storage can hold two values of one key when the database was lost: a
        /// replaced value's file stays until it is reclaimed. The files are found in no particular order, so a value this
        /// run restored gives way to one created after it. A row this run did not write always stays.
        /// </summary>
        private async Task GiveWayAsync(ExtentHeader header, Dictionary<string, RehydrationRestored> restored, RehydrationReport report, Dictionary<string, long> targetCount, Dictionary<string, long> targetBytes, HashSet<string> counted, CancellationToken token)
        {
            Extent? current = await _Db.Extents.ReadActiveRowAsync(header.ContainerId, header.Key, token).ConfigureAwait(false);
            if (current == null || !restored.TryGetValue(current.Id, out RehydrationRestored? earlier)) return;
            if (header.CreatedUtc <= earlier.Header.CreatedUtc) return;
            await WithdrawAsync(current.Id, earlier, restored, report, targetCount, targetBytes, counted, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Take back a row this run restored. Its file is kept and reported, as every file without a row is.
        /// </summary>
        private async Task WithdrawAsync(string id, RehydrationRestored earlier, Dictionary<string, RehydrationRestored> restored, RehydrationReport report, Dictionary<string, long> targetCount, Dictionary<string, long> targetBytes, HashSet<string> counted, CancellationToken token)
        {
            if (_Db.Shards != null) await _Db.Shards.ForgetAsync(earlier.SnapshotId == null ? new string[] { id } : new string[] { earlier.SnapshotId, id }, true, token).ConfigureAwait(false);
            else await _Db.Extents.PurgeAsync(id, token).ConfigureAwait(false);
            restored.Remove(id);
            counted.Remove(id);
            targetCount[earlier.Header.ContainerId] -= 1;
            targetBytes[earlier.Header.ContainerId] -= earlier.CountedBytes;
            report.RowsAdded--;
            if (earlier.SnapshotId != null) report.StructuredRestored--;
            report.Drift.Add("Extent " + earlier.Header.ExtentId + " (" + RedisKeyCodec.Display(earlier.Header.Key) + ") holds an older value of a key whose newer value is also in storage; the newer one is restored and the older file is kept.");
            AddUnreferenced(report, earlier.Location, earlier.Header.SizeBytes);
        }

        private async Task ReportStaleSnapshotsAsync(RehydrationReport report, CancellationToken token)
        {
            IStructuredValueMethods? values = _Db.StructuredValues;
            if (values == null) return;

            report.StaleSnapshots = await values.CountStaleSnapshotsAsync(token).ConfigureAwait(false);
            if (report.StaleSnapshots == 0) return;

            IReadOnlyList<Extent> stale = await values.ListStaleSnapshotsAsync(TimeSpan.Zero, _StaleDriftLimit, token).ConfigureAwait(false);
            foreach (Extent extent in stale)
            {
                string when = extent.SnapshotUtc.HasValue ? "last written " + extent.SnapshotUtc.Value.ToString("o") : "never written";
                report.Drift.Add("Structured value " + extent.Id + " (" + extent.Key + ") has a stale snapshot (" + when + ", changed " + extent.LastUpdateUtc.ToString("o") + ").");
            }
            if (report.StaleSnapshots > stale.Count) report.Drift.Add((report.StaleSnapshots - stale.Count) + " more stale snapshot(s) not listed.");
        }

        private async Task RegisterSnapshotsAsync(RehydrationReport report, CancellationToken token)
        {
            SnapshotRegistration registration = await SnapshotService.RegisterFromManifestsAsync(_Db, _Storage, _Logging, token).ConfigureAwait(false);
            report.SnapshotsRestored += registration.Snapshots;
            report.SnapshotObjectsMissing += registration.ObjectsMissing;
            report.SnapshotObjectsAdded += registration.ObjectsAdded;
            report.Drift.AddRange(registration.Missing);
            if (registration.ObjectsMissing > registration.Missing.Count) report.Drift.Add((registration.ObjectsMissing - registration.Missing.Count) + " more object(s) missing from snapshots not listed; see the log.");
            if (registration.Failed > 0) report.Drift.Add(registration.Failed + " snapshot manifest(s) could not be registered; see the log.");
            if (registration.Extents.Count == 0) return;

            // Their files are referenced now.
            for (int i = report.UnreferencedExtentIds.Count - 1; i >= 0; i--)
            {
                if (!registration.Extents.TryGetValue(report.UnreferencedExtentIds[i], out long bytes)) continue;
                report.UnreferencedExtentIds.RemoveAt(i);
                report.UnreferencedFiles = Math.Max(0, report.UnreferencedFiles - 1);
                report.UnreferencedBytes = Math.Max(0, report.UnreferencedBytes - bytes);
            }
            report.UnreferencedLocations.RemoveAll(location => registration.Extents.ContainsKey(location.Substring(location.LastIndexOf('/') + 1)));
        }

        private static void AddUnreferenced(RehydrationReport report, string location, long bytes)
        {
            report.UnreferencedFiles++;
            report.UnreferencedBytes += bytes;
            report.UnreferencedExtentIds.Add(location.Substring(location.LastIndexOf('/') + 1));
            if (report.UnreferencedLocations.Count < _MaxUnreferencedLocations) report.UnreferencedLocations.Add(location);
        }

        private static void AddTarget(Dictionary<string, long> targetCount, Dictionary<string, long> targetBytes, string containerId, long bytes)
        {
            if (!targetCount.ContainsKey(containerId)) { targetCount[containerId] = 0; targetBytes[containerId] = 0; }
            targetCount[containerId] += 1;
            targetBytes[containerId] += bytes;
        }

        private async Task RemoveOrphansAsync(bool mutate, RehydrationReport report, Dictionary<string, long> targetCount, Dictionary<string, long> targetBytes, HashSet<string> counted, CancellationToken token)
        {
            string? continuation = null;
            string? previous = null;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                EnumerationQuery query = new EnumerationQuery { MaxResults = 200, Ordering = EnumerationOrderEnum.CreatedAscending, ContinuationToken = continuation };
                EnumerationResult<Extent> page = await _Db.Extents.EnumerateAsync(null, query, true, token).ConfigureAwait(false);

                foreach (Extent extent in page.Objects)
                {
                    // The names of a hard-linked file follow each other in this order; its row is looked at once.
                    if (String.Equals(extent.Id, previous, StringComparison.Ordinal)) continue;
                    previous = extent.Id;
                    if (extent.ValueType != ValueTypeEnum.String)
                    {
                        // A noncurrent structured version (D10, V25) lives in its member rows and has no snapshot of
                        // its own; it is neither counted as an object nor re-snapshotted.
                        if (extent.State == ExtentStateEnum.Noncurrent) continue;

                        // A structured value lives in its member rows; a missing snapshot file is not data loss.
                        // Count it, and have the snapshot writer write it again.
                        if (counted.Add(extent.Id)) AddTarget(targetCount, targetBytes, extent.ContainerId, extent.SizeBytes);
                        bool hasFile = !String.IsNullOrEmpty(extent.StorageLocation) && await _Storage.For(extent).ExistsAsync(extent.StorageLocation, token).ConfigureAwait(false);
                        if (!hasFile)
                        {
                            report.Drift.Add("Structured value " + extent.Id + " (" + extent.Key + ") has no snapshot file" + (mutate ? "; marked for a new snapshot." : "."));
                            if (mutate && _Db.StructuredValues != null) await _Db.StructuredValues.MarkSnapshotStaleAsync(extent.Id, token).ConfigureAwait(false);
                        }
                        continue;
                    }

                    // FP1.1: inline content lives in the row and a piece list in its data extents (held by reference), so
                    // neither has a file of its own to miss.
                    if (extent.ContentForm != ContentFormEnum.Extent)
                    {
                        if (extent.State == ExtentStateEnum.Active && counted.Add(extent.Id)) AddTarget(targetCount, targetBytes, extent.ContainerId, extent.SizeBytes);
                        continue;
                    }

                    bool exists = await _Storage.For(extent).ExistsAsync(extent.StorageLocation, token).ConfigureAwait(false);
                    if (exists)
                    {
                        // A restored object shares its file with the extent the backup kept (D37); the file's header
                        // names that extent, so the object is counted here.
                        if (!String.IsNullOrEmpty(extent.FileExtentId) && counted.Add(extent.Id)) AddTarget(targetCount, targetBytes, extent.ContainerId, extent.SizeBytes);
                        continue;
                    }

                    if (mutate)
                    {
                        // Through the reclaimer: a row a backup references stays (retained) and is reported.
                        Extent? tomb = await _Db.Extents.MarkDeletingAsync(extent.ContainerId, extent.Key, token).ConfigureAwait(false);
                        ExtentReclaimOutcomeEnum outcome = await _Reclaimer.ReclaimAsync(tomb ?? extent, token).ConfigureAwait(false);
                        if (outcome == ExtentReclaimOutcomeEnum.Destroyed) report.RowsRemoved++;
                        else report.Drift.Add("Extent " + extent.Id + " (" + extent.Key + ") has no backing file but a backup references it; its row is kept as retained.");
                    }
                    else
                    {
                        report.Drift.Add("Extent " + extent.Id + " (" + extent.Key + ") is in the database but has no backing file.");
                    }
                }

                if (page.EndOfResults) break;
                continuation = page.ContinuationToken;
                if (continuation == null) break;
            }
        }

        private async Task ReconcileCountersAsync(Dictionary<string, long> targetCount, Dictionary<string, long> targetBytes, bool mutate, RehydrationReport report, CancellationToken token)
        {
            // The stored counters as they are: reading a container shows one that drifted below zero as zero.
            Dictionary<string, ContainerStatistics> stored = new Dictionary<string, ContainerStatistics>(StringComparer.Ordinal);
            foreach (ContainerStatistics statistics in await _Db.Containers.ReadAllStatisticsAsync(token).ConfigureAwait(false)) stored[statistics.Id] = statistics;

            foreach (KeyValuePair<string, long> entry in targetCount)
            {
                if (!stored.TryGetValue(entry.Key, out ContainerStatistics? container)) continue;

                long countDelta = entry.Value - container.ObjectCount;
                long byteDelta = targetBytes[entry.Key] - container.TotalBytes;

                if (countDelta == 0 && byteDelta == 0) continue;

                if (mutate) await _Db.Containers.AdjustCountersAsync(entry.Key, countDelta, byteDelta, token).ConfigureAwait(false);
                else report.Drift.Add("Container " + container.Name + " counters drift: count " + countDelta + ", bytes " + byteDelta + ".");
            }
        }

        private Extent BuildExtent(ExtentHeader header, string location)
        {
            if (header.ObjectId == 0) _AllocatedObjectIds.Add(header.ExtentId);
            return new Extent
            {
                Id = header.ExtentId,
                ContainerId = header.ContainerId,
                Key = header.Key,
                State = ExtentStateEnum.Active,
                SizeBytes = header.SizeBytes,
                Sha256 = header.Sha256,
                Md5 = header.Md5,
                Etag = header.Etag,
                ContentType = header.ContentType,
                StorageDriver = _Storage.Type,
                StorageLocation = location,
                HasMetadataObject = header.Object != null,
                Labels = new List<string>(header.Labels),
                Tags = new Dictionary<string, string>(header.Tags),
                CreatedUtc = header.CreatedUtc,
                ExpiresUtc = header.ExpiresUtc,
                ValueType = header.ValueType,
                Version = header.Version,
                MemberCount = header.MemberCount,
                MemberBytes = header.MemberBytes,
                EncodingHint = header.EncodingHint,
                // S06: a string's user metadata, content headers, checksum, and part layout travel in its header.
                Attributes = header.ValueType == ValueTypeEnum.String ? ObjectAttributes.CloneOrNull(header.Attributes) : null,
                // FP1: the object ID and POSIX attributes the file names (zero and null in a file written before 0.7.0).
                ObjectId = header.ObjectId,
                Posix = PosixAttributes.CloneOrNull(header.Posix),
                PosixExplicit = header.Posix != null
            };
        }

        #endregion
    }
}
