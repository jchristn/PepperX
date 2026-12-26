namespace PepperX.Core.Database.Memory.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Database.Postgresql.Implementations;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;
    using PepperX.Core.Memory;
    using PepperX.Core.Memory.Engine;
    using PepperX.Core.Models;
    using PepperX.Core.Storage.Format;

    /// <summary>
    /// Memory-mode container snapshots (archive/SNAPSHOTS_AND_CLONES_PLAN.md SN9). A capture takes the container gate's write side, so no
    /// command or script is inside the container, and copies every current object, noncurrent version, and delete marker: a string
    /// shares its immutable payload, and a structured value is deep-copied into the snapshot file format. Each copy is a payload
    /// record of the store under <see cref="LocationPrefix"/>, so snapshot reads go through the Memory storage driver as they go
    /// through disk storage in Durable mode. Copied bytes count against <c>MaxMemoryBytes</c>; a capture that does not fit fails
    /// instead of evicting. Everything here is lost when the process stops.
    /// </summary>
    public sealed partial class MemorySnapshotMethods : ISnapshotMethods
    {
        #region Public-Members

        /// <summary>
        /// The location prefix of snapshot payload records. The Memory storage driver leaves such records out of its extent listing.
        /// </summary>
        public const string LocationPrefix = "~snapshots/";

        /// <summary>
        /// The container identifier snapshot payload records carry, so deleting a container leaves its snapshots.
        /// </summary>
        public const string RecordContainerId = "~snapshots";

        #endregion

        #region Private-Members

        private readonly MemoryStore _Store;
        private readonly object _Sync = new object();
        private readonly Dictionary<string, Held> _Snapshots = new Dictionary<string, Held>(StringComparer.Ordinal);
        private readonly Dictionary<string, SnapshotSchedule> _Schedules = new Dictionary<string, SnapshotSchedule>(StringComparer.Ordinal);
        private readonly Dictionary<string, CloneRecord> _Clones = new Dictionary<string, CloneRecord>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate over a store.
        /// </summary>
        /// <param name="store">Store.</param>
        public MemorySnapshotMethods(MemoryStore store)
        {
            _Store = store ?? throw new ArgumentNullException(nameof(store));
        }

        #endregion

        #region Public-Methods-Snapshots

        /// <inheritdoc />
        public Task<bool> CreateAsync(Snapshot snapshot, CancellationToken token = default)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            lock (_Sync)
            {
                foreach (Held held in _Snapshots.Values)
                {
                    if (String.Equals(held.Model.ContainerId, snapshot.ContainerId, StringComparison.Ordinal) && String.Equals(held.Model.Name, snapshot.Name, StringComparison.Ordinal)) return Task.FromResult(false);
                }
                Snapshot copy = Copy(snapshot);
                copy.LastUpdateUtc = DateTime.UtcNow;
                _Snapshots[copy.Id] = new Held(copy);
                return Task.FromResult(true);
            }
        }

        /// <inheritdoc />
        public Task<Snapshot?> ReadAsync(string id, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            lock (_Sync)
            {
                return Task.FromResult(_Snapshots.TryGetValue(id, out Held? held) ? Copy(held.Model) : null);
            }
        }

        /// <inheritdoc />
        public Task<Snapshot?> ReadByNameAsync(string containerId, string name, CancellationToken token = default)
        {
            lock (_Sync)
            {
                foreach (Held held in _Snapshots.Values)
                {
                    if (String.Equals(held.Model.ContainerId, containerId, StringComparison.Ordinal) && String.Equals(held.Model.Name, name, StringComparison.Ordinal)) return Task.FromResult<Snapshot?>(Copy(held.Model));
                }
                return Task.FromResult<Snapshot?>(null);
            }
        }

        /// <inheritdoc />
        public Task<Snapshot?> ReadByContainerNameAsync(string containerName, string nameOrId, CancellationToken token = default)
        {
            lock (_Sync)
            {
                Snapshot? best = null;
                foreach (Held held in _Snapshots.Values)
                {
                    Snapshot s = held.Model;
                    if (!String.Equals(s.ContainerName, containerName, StringComparison.Ordinal)) continue;
                    if (!String.Equals(s.Name, nameOrId, StringComparison.Ordinal) && !String.Equals(s.Id, nameOrId, StringComparison.Ordinal)) continue;
                    if (best == null || String.CompareOrdinal(s.Id, best.Id) > 0) best = s;
                }
                return Task.FromResult(best == null ? null : Copy(best));
            }
        }

        /// <inheritdoc />
        public Task<long> CountByContainerNameAsync(string containerName, string name, CancellationToken token = default)
        {
            lock (_Sync)
            {
                long count = 0;
                foreach (Held held in _Snapshots.Values)
                {
                    if (String.Equals(held.Model.ContainerName, containerName, StringComparison.Ordinal) && String.Equals(held.Model.Name, name, StringComparison.Ordinal)) count++;
                }
                return Task.FromResult(count);
            }
        }

        /// <inheritdoc />
        public Task<EnumerationResult<Snapshot>> EnumerateAsync(string? containerId, string? containerName, IReadOnlyCollection<string>? containerNames, SnapshotKindEnum? kind, int maxResults, string? continuationToken, int skip, CancellationToken token = default)
        {
            maxResults = Math.Clamp(maxResults, 1, 1000);
            skip = Math.Max(0, skip);
            HashSet<string>? names = containerNames == null ? null : new HashSet<string>(containerNames, StringComparer.Ordinal);
            List<Snapshot> matching = new List<Snapshot>();
            lock (_Sync)
            {
                foreach (Held held in _Snapshots.Values)
                {
                    Snapshot s = held.Model;
                    if (containerId != null && !String.Equals(s.ContainerId, containerId, StringComparison.Ordinal)) continue;
                    if (containerName != null && !String.Equals(s.ContainerName, containerName, StringComparison.Ordinal)) continue;
                    if (names != null && !names.Contains(s.ContainerName)) continue;
                    if (kind.HasValue && s.Kind != kind.Value) continue;
                    matching.Add(Copy(s));
                }
            }
            matching.Sort((a, b) => String.CompareOrdinal(b.Id, a.Id));
            long total = matching.Count;
            List<Snapshot> after = continuationToken == null ? matching : matching.FindAll(s => String.CompareOrdinal(s.Id, continuationToken) < 0);
            List<Snapshot> page = after.GetRange(Math.Min(skip, after.Count), Math.Min(maxResults, Math.Max(0, after.Count - skip)));
            EnumerationResult<Snapshot> result = new EnumerationResult<Snapshot> { MaxResults = maxResults, TotalRecords = total, Objects = page };
            long remaining = after.Count - skip - page.Count;
            result.RecordsRemaining = remaining > 0 ? remaining : 0;
            result.EndOfResults = remaining <= 0;
            if (!result.EndOfResults && page.Count > 0) result.ContinuationToken = page[page.Count - 1].Id;
            result.EndUtc = DateTime.UtcNow;
            return Task.FromResult(result);
        }

        /// <inheritdoc />
        public Task<long> CountLimitedAsync(string containerId, CancellationToken token = default)
        {
            lock (_Sync)
            {
                long count = 0;
                foreach (Held held in _Snapshots.Values)
                {
                    Snapshot s = held.Model;
                    if (String.Equals(s.ContainerId, containerId, StringComparison.Ordinal) && (s.Kind == SnapshotKindEnum.Manual || s.Kind == SnapshotKindEnum.Scheduled) && s.State != SnapshotStateEnum.Failed) count++;
                }
                return Task.FromResult(count);
            }
        }

        /// <inheritdoc />
        public async Task<SnapshotCaptureResult> CaptureAsync(Snapshot snapshot, IBackupCaptureSink sink, int maxStallMs, int attempts, int pageSize, CancellationToken token = default)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            MemoryContainer container = _Store.GetContainer(snapshot.ContainerId) ?? throw new ContainerNotFoundException(snapshot.ContainerName);
            SnapshotCaptureResult result = new SnapshotCaptureResult();
            List<Copied> copies = new List<Copied>();
            long rootObjectId = 0;
            FsRootAttributes? root = null;
            List<KeyValuePair<long, string>> implicitFolders;

            long started = Stopwatch.GetTimestamp();
            if (!await container.Gate.EnterWriteAsync(TimeSpan.FromMilliseconds(Math.Max(1, maxStallMs)), token).ConfigureAwait(false))
            {
                PepperX.Core.Telemetry.SnapshotTelemetry.FenceTimedOut();
                throw new CaptureFenceTimeoutException("A script held container '" + snapshot.ContainerName + "' for more than " + maxStallMs + " ms (Snapshots.MaxCaptureStallMs); try again.");
            }
            try
            {
                result.AsOfUtc = DateTime.UtcNow;
                rootObjectId = container.RootObjectId;
                root = container.ReadRootAttributes();
                implicitFolders = container.SnapshotFolders();
                long nowMs = MemoryEntry.ToUnixMs(result.AsOfUtc);
                Dictionary<string, MemoryEntry> live = new Dictionary<string, MemoryEntry>(StringComparer.Ordinal);
                foreach (MemoryEntry entry in container.SnapshotEntries())
                {
                    if (entry.Removed || entry.PendingNew || entry.IsExpiredAt(nowMs)) continue;
                    live[entry.Key] = entry;
                }

                foreach (string key in container.SnapshotVersionedKeys())
                {
                    token.ThrowIfCancellationRequested();
                    long seq = 0;
                    foreach (MemoryVersion version in container.SnapshotVersions(key))
                    {
                        if (version.Dropped) continue;
                        seq++;
                        if (version.IsDeleteMarker)
                        {
                            BackupObjectRecord marker = BackupObjectRecord.FromExtent(version.Metadata, snapshot.ContainerName);
                            marker.IsDeleteMarker = true;
                            marker.State = ExtentStateEnum.DeleteMarker;
                            marker.ExtentId = String.Empty;
                            marker.FileExtentId = String.Empty;
                            marker.StorageLocation = String.Empty;
                            marker.VersionSequence = seq;
                            copies.Add(new Copied(marker, null));
                            result.VersionCount++;
                            continue;
                        }
                        if (version.Entry == null) continue;
                        Copied? copied = CopyEntry(snapshot, version.Entry, ExtentStateEnum.Noncurrent, seq, result.Warnings);
                        if (copied == null) continue;
                        copies.Add(copied);
                        result.VersionCount++;
                    }

                    if (live.TryGetValue(key, out MemoryEntry? current))
                    {
                        Copied? copied = CopyEntry(snapshot, current, ExtentStateEnum.Active, seq + 1, result.Warnings);
                        if (copied == null) continue;
                        if (container.HasLinks)
                        {
                            // FP4.9: each name of a linked file is an entry of its own; it records the others.
                            List<string>? names;
                            lock (container.SyncRoot) names = container.LinkedNamesLocked(key) is List<string> linked ? new List<string>(linked) : null;
                            if (names != null)
                            {
                                names.Remove(key);
                                names.Sort(StringComparer.Ordinal);
                                copied.Record.Links = names;
                            }
                        }
                        copies.Add(copied);
                        result.ObjectCount++;
                        result.TotalBytes += copied.Record.SizeBytes;
                    }
                }
            }
            finally
            {
                container.Gate.ExitWrite();
            }
            result.StallMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            result.Attempts = 1;

            // The copies count against the memory limit, all or nothing; a capture never evicts to make room.
            long bytes = 0;
            foreach (Copied c in copies)
            {
                if (c.Stored != null) bytes += c.Stored.AccountedBytes;
            }
            // Inline content counts as a copy; pieces are shared with the files and count only once nobody else pays for them.
            MemorySnapshotContent content = new MemorySnapshotContent();
            foreach (Copied c in copies) content.Add(c.Record);
            bytes += content.InlineBytes;
            long unpaid = MemoryStore.UnchargedBytes(content.Payloads);
            if (bytes + unpaid > 0 && !_Store.Accountant.TryReserve(bytes + unpaid, _Store.MaxMemoryBytes))
            {
                throw new InsufficientStorageException("A snapshot of container '" + snapshot.ContainerName + "' needs " + bytes.ToString(CultureInfo.InvariantCulture)
                    + " bytes, more than MaxMemoryBytes leaves free; snapshots never evict. Delete snapshots or raise the limit.");
            }

            _Store.Accountant.Release(unpaid);
            content.Hold(_Store);

            List<BackupObjectRecord> entries = new List<BackupObjectRecord>(copies.Count);
            List<string> locations = new List<string>();
            foreach (Copied c in copies)
            {
                if (c.Stored != null)
                {
                    _Store.AddPayloadRecord(c.Stored, c.Stored.AccountedBytes);
                    locations.Add(c.Stored.Location);
                }
                entries.Add(c.Record);
                if (c.Record.ValueType != ValueTypeEnum.String && c.Stored != null) result.SnapshotsWritten++;
            }

            bool kept = false;
            lock (_Sync)
            {
                if (_Snapshots.TryGetValue(snapshot.Id, out Held? held) && held.Model.State == SnapshotStateEnum.Capturing)
                {
                    held.SetEntries(entries, locations, bytes);
                    held.Folders = FoldersOf(rootObjectId, entries);
                    // A folder that exists only through the names under it has no entry, but may have an ID by which it is asked for.
                    foreach (KeyValuePair<long, string> folder in implicitFolders) held.Folders.TryAdd(folder.Key, folder.Value);
                    held.Root = root;
                    held.Content = content;
                    kept = true;
                }
            }
            if (!kept)
            {
                foreach (string location in locations) _Store.RemovePayloadRecord(location);
                content.Release(_Store);
            }
            if (sink != null) await sink.OnProgressAsync(copies.Count, copies.Count, token).ConfigureAwait(false);
            return result;
        }

        /// <inheritdoc />
        public Task<Snapshot?> CompleteAsync(Snapshot snapshot, string? manifestLocation, CancellationToken token = default)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            lock (_Sync)
            {
                if (!_Snapshots.TryGetValue(snapshot.Id, out Held? held) || held.Model.State != SnapshotStateEnum.Capturing) return Task.FromResult<Snapshot?>(null);
                Snapshot s = held.Model;
                s.State = SnapshotStateEnum.Ready;
                s.AsOfUtc = snapshot.AsOfUtc;
                s.CompletedUtc = DateTime.UtcNow;
                s.ObjectCount = snapshot.ObjectCount;
                s.VersionCount = snapshot.VersionCount;
                s.TotalBytes = snapshot.TotalBytes;
                s.CaptureStallMs = snapshot.CaptureStallMs;
                s.ExclusiveBytes = held.ChargedBytes;
                s.ExclusiveBytesUtc = DateTime.UtcNow;
                s.LastUpdateUtc = DateTime.UtcNow;
                return Task.FromResult<Snapshot?>(Copy(s));
            }
        }

        /// <inheritdoc />
        public Task WriteSearchCatalogAsync(string id, string? catalogJson, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            lock (_Sync)
            {
                if (_Snapshots.TryGetValue(id, out Held? held)) held.SearchCatalog = catalogJson;
            }
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task<string?> ReadSearchCatalogAsync(string id, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            lock (_Sync)
            {
                return Task.FromResult(_Snapshots.TryGetValue(id, out Held? held) ? held.SearchCatalog : null);
            }
        }

        /// <inheritdoc />
        public Task<IAsyncDisposable> HoldAsync(string id, CancellationToken token = default)
        {
            // One process holds the data, so the service's own record of what it reads is enough.
            return Task.FromResult<IAsyncDisposable>(new NoHold());
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<Extent>> FailAsync(string id, string error, CancellationToken token = default)
        {
            List<string> drop;
            MemorySnapshotContent? kept;
            lock (_Sync)
            {
                if (!_Snapshots.TryGetValue(id, out Held? held) || (held.Model.State != SnapshotStateEnum.Capturing && held.Model.State != SnapshotStateEnum.Failed))
                    return Task.FromResult<IReadOnlyList<Extent>>(Array.Empty<Extent>());
                held.Model.State = SnapshotStateEnum.Failed;
                held.Model.Error = error;
                held.Model.CompletedUtc = DateTime.UtcNow;
                held.Model.LastUpdateUtc = DateTime.UtcNow;
                kept = held.Content;
                drop = held.ClearEntries();
            }
            foreach (string location in drop) _Store.RemovePayloadRecord(location);
            kept?.Release(_Store);
            return Task.FromResult<IReadOnlyList<Extent>>(Array.Empty<Extent>());
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<Extent>?> DeleteAsync(string id, CancellationToken token = default)
        {
            List<string> drop;
            MemorySnapshotContent? kept;
            lock (_Sync)
            {
                if (!_Snapshots.Remove(id, out Held? held)) return Task.FromResult<IReadOnlyList<Extent>?>(null);
                kept = held.Content;
                drop = held.ClearEntries();
            }
            foreach (string location in drop) _Store.RemovePayloadRecord(location);
            kept?.Release(_Store);
            return Task.FromResult<IReadOnlyList<Extent>?>(Array.Empty<Extent>());
        }

        /// <inheritdoc />
        public Task<EnumerationResult<BackupObjectRecord>> EnumerateEntriesAsync(string snapshotId, string? prefix, bool includeVersions, int maxResults, string? continuationToken, int skip, CancellationToken token = default)
        {
            maxResults = Math.Clamp(maxResults, 1, 1000);
            skip = Math.Max(0, skip);
            (string? afterKey, long afterSeq) = DecodePosition(continuationToken);
            IReadOnlyList<BackupObjectRecord> view = ListingView(snapshotId);

            long total = 0;
            long available = 0;
            List<BackupObjectRecord> page = new List<BackupObjectRecord>();
            int skipped = 0;
            DateTime now = DateTime.UtcNow;
            foreach (BackupObjectRecord r in view)
            {
                if (!Matches(r, prefix, !includeVersions)) continue;
                if (r.ExpiresUtc.HasValue && r.ExpiresUtc.Value <= now) continue;
                total++;
                if (afterKey != null)
                {
                    int c = RedisKeyComparer.Instance.Compare(r.Key, afterKey);
                    if (c < 0 || (c == 0 && r.VersionSequence >= afterSeq)) continue;
                }
                available++;
                if (skipped < skip)
                {
                    skipped++;
                    continue;
                }
                if (page.Count < maxResults) page.Add(r);
            }

            EnumerationResult<BackupObjectRecord> result = new EnumerationResult<BackupObjectRecord> { MaxResults = maxResults, TotalRecords = total, Objects = page };
            long remaining = available - skip - page.Count;
            result.RecordsRemaining = remaining > 0 ? remaining : 0;
            result.EndOfResults = remaining <= 0;
            if (!result.EndOfResults && page.Count > 0) result.ContinuationToken = EncodePosition(page[page.Count - 1].Key, page[page.Count - 1].VersionSequence);
            result.EndUtc = DateTime.UtcNow;
            return Task.FromResult(result);
        }

        /// <inheritdoc />
        public Task<BackupObjectRecord?> ReadEntryAsync(string snapshotId, string key, string? versionId, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            foreach (BackupObjectRecord r in EntriesOf(snapshotId, key))
            {
                if (versionId == null ? r.State == ExtentStateEnum.Active && !r.IsDeleteMarker : String.Equals(r.VersionId, versionId, StringComparison.Ordinal)) return Task.FromResult<BackupObjectRecord?>(r);
            }
            return Task.FromResult<BackupObjectRecord?>(null);
        }

        /// <inheritdoc />
        public Task<List<BackupObjectRecord>> ReadEntriesOfKeysAsync(string snapshotId, IReadOnlyCollection<string> keys, CancellationToken token = default)
        {
            if (keys == null) throw new ArgumentNullException(nameof(keys));
            List<string> sorted = new List<string>(new HashSet<string>(keys, StringComparer.Ordinal));
            sorted.Sort(RedisKeyComparer.Instance);
            List<BackupObjectRecord> result = new List<BackupObjectRecord>();
            foreach (string key in sorted) result.AddRange(EntriesOf(snapshotId, key));
            return Task.FromResult(result);
        }

        /// <inheritdoc />
        public Task<List<BackupObjectRecord>> ReadEntriesBatchAsync(string snapshotId, string? prefix, string? afterKey, long afterSequence, int limit, CancellationToken token = default)
        {
            limit = Math.Max(1, limit);
            List<BackupObjectRecord> result = new List<BackupObjectRecord>();
            IReadOnlyList<BackupObjectRecord> entries = Entries(snapshotId);
            int start = afterKey == null ? 0 : LowerBound(entries, afterKey);
            for (int i = start; i < entries.Count && result.Count < limit; i++)
            {
                BackupObjectRecord r = entries[i];
                if (afterKey != null)
                {
                    int c = RedisKeyComparer.Instance.Compare(r.Key, afterKey);
                    if (c < 0 || (c == 0 && r.VersionSequence <= afterSequence)) continue;
                }
                if (!Matches(r, prefix, false)) continue;
                result.Add(r);
            }
            return Task.FromResult(result);
        }

        /// <inheritdoc />
        public Task<long> CountEntriesAsync(string snapshotId, string? prefix, bool currentOnly, CancellationToken token = default)
        {
            long count = 0;
            foreach (BackupObjectRecord r in Entries(snapshotId))
            {
                if (Matches(r, prefix, currentOnly)) count++;
            }
            return Task.FromResult(count);
        }

        /// <inheritdoc />
        public Task<int> RegisterAsync(Snapshot snapshot, IReadOnlyList<Extent> extents, IReadOnlyList<BackupObjectRecord> entries, CancellationToken token = default)
        {
            throw new NotSupportedInModeException(ServerModeEnum.Memory, "Memory-mode snapshots live only in process memory; there are no manifests to register.");
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<string>> ListExpiredAsync(CancellationToken token = default)
        {
            DateTime now = DateTime.UtcNow;
            List<string> ids = new List<string>();
            lock (_Sync)
            {
                foreach (Held held in _Snapshots.Values)
                {
                    Snapshot s = held.Model;
                    if ((s.State == SnapshotStateEnum.Ready || s.State == SnapshotStateEnum.Failed) && s.ExpiresUtc.HasValue && s.ExpiresUtc.Value <= now) ids.Add(s.Id);
                }
            }
            ids.Sort(StringComparer.Ordinal);
            return Task.FromResult<IReadOnlyList<string>>(ids);
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<Snapshot>> ListByScheduleAsync(string scheduleId, CancellationToken token = default)
        {
            List<Snapshot> list = new List<Snapshot>();
            lock (_Sync)
            {
                foreach (Held held in _Snapshots.Values)
                {
                    if (held.Model.State == SnapshotStateEnum.Ready && String.Equals(held.Model.ScheduleId, scheduleId, StringComparison.Ordinal)) list.Add(Copy(held.Model));
                }
            }
            list.Sort((a, b) => String.CompareOrdinal(b.Id, a.Id));
            return Task.FromResult<IReadOnlyList<Snapshot>>(list);
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<string>> ListStaleCapturingAsync(TimeSpan unchangedFor, CancellationToken token = default)
        {
            DateTime cutoff = DateTime.UtcNow - unchangedFor;
            List<string> ids = new List<string>();
            lock (_Sync)
            {
                foreach (Held held in _Snapshots.Values)
                {
                    if (held.Model.State == SnapshotStateEnum.Capturing && held.Model.LastUpdateUtc < cutoff) ids.Add(held.Model.Id);
                }
            }
            ids.Sort(StringComparer.Ordinal);
            return Task.FromResult<IReadOnlyList<string>>(ids);
        }

        /// <inheritdoc />
        public Task TouchAsync(string id, CancellationToken token = default)
        {
            lock (_Sync)
            {
                if (_Snapshots.TryGetValue(id, out Held? held) && held.Model.State == SnapshotStateEnum.Capturing) held.Model.LastUpdateUtc = DateTime.UtcNow;
            }
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task<int> ComputeExclusiveBytesAsync(TimeSpan olderThan, int limit, CancellationToken token = default)
        {
            // Every copy is the snapshot's own and charged to it; the figure is fixed when the capture completes.
            DateTime cutoff = DateTime.UtcNow - olderThan;
            int computed = 0;
            lock (_Sync)
            {
                foreach (Held held in _Snapshots.Values)
                {
                    if (computed >= limit) break;
                    Snapshot s = held.Model;
                    if (s.State != SnapshotStateEnum.Ready || (s.ExclusiveBytesUtc.HasValue && s.ExclusiveBytesUtc.Value >= cutoff)) continue;
                    s.ExclusiveBytes = held.ChargedBytes;
                    s.ExclusiveBytesUtc = DateTime.UtcNow;
                    computed++;
                }
            }
            return Task.FromResult(computed);
        }

        /// <inheritdoc />
        public Task<SnapshotSummary> ReadSummaryAsync(CancellationToken token = default)
        {
            SnapshotSummary summary = new SnapshotSummary();
            lock (_Sync)
            {
                foreach (Held held in _Snapshots.Values)
                {
                    summary.SnapshotCount++;
                    if (held.Model.State == SnapshotStateEnum.Ready) summary.ReadySnapshots++;
                    summary.ExclusiveBytes += held.Model.ExclusiveBytes ?? 0;
                    summary.ReferencedExtents += held.Locations.Count;
                }
                foreach (CloneRecord clone in _Clones.Values)
                {
                    if (clone.State == CloneStateEnum.Copying) summary.ClonesCopying++;
                }
                foreach (SnapshotSchedule schedule in _Schedules.Values)
                {
                    if (schedule.Enabled) summary.EnabledSchedules++;
                }
            }
            return Task.FromResult(summary);
        }

        /// <inheritdoc />
        public Task<(long SnapshotOnlyBytes, long SharedBytes)> ReadContainerSpaceAsync(string containerId, CancellationToken token = default)
        {
            // Every snapshot copy is charged separately from the live objects, so nothing counts as shared.
            long bytes = 0;
            lock (_Sync)
            {
                foreach (Held held in _Snapshots.Values)
                {
                    if (String.Equals(held.Model.ContainerId, containerId, StringComparison.Ordinal)) bytes += held.ChargedBytes;
                }
            }
            return Task.FromResult((bytes, 0L));
        }

        #endregion

        #region Public-Methods-Schedules

        /// <inheritdoc />
        public Task<bool> UpsertScheduleAsync(SnapshotSchedule schedule, CancellationToken token = default)
        {
            if (schedule == null) throw new ArgumentNullException(nameof(schedule));
            lock (_Sync)
            {
                foreach (SnapshotSchedule other in _Schedules.Values)
                {
                    if (!String.Equals(other.Id, schedule.Id, StringComparison.Ordinal) && String.Equals(other.ContainerId, schedule.ContainerId, StringComparison.Ordinal)
                        && String.Equals(other.Name, schedule.Name, StringComparison.Ordinal)) return Task.FromResult(false);
                }
                SnapshotSchedule copy = Copy(schedule);
                if (_Schedules.TryGetValue(schedule.Id, out SnapshotSchedule? existing))
                {
                    copy.CreatedUtc = existing.CreatedUtc;
                    copy.LastRunUtc = existing.LastRunUtc;
                    copy.LastSnapshotId = existing.LastSnapshotId;
                    copy.LastError = existing.LastError;
                    copy.ContainerId = existing.ContainerId;
                    copy.ContainerName = existing.ContainerName;
                }
                copy.LastUpdateUtc = DateTime.UtcNow;
                _Schedules[copy.Id] = copy;
                return Task.FromResult(true);
            }
        }

        /// <inheritdoc />
        public Task<SnapshotSchedule?> ReadScheduleAsync(string id, CancellationToken token = default)
        {
            lock (_Sync)
            {
                return Task.FromResult(_Schedules.TryGetValue(id, out SnapshotSchedule? s) ? Copy(s) : null);
            }
        }

        /// <inheritdoc />
        public Task<SnapshotSchedule?> ReadScheduleByNameAsync(string containerId, string name, CancellationToken token = default)
        {
            lock (_Sync)
            {
                foreach (SnapshotSchedule s in _Schedules.Values)
                {
                    if (String.Equals(s.ContainerId, containerId, StringComparison.Ordinal) && String.Equals(s.Name, name, StringComparison.Ordinal)) return Task.FromResult<SnapshotSchedule?>(Copy(s));
                }
                return Task.FromResult<SnapshotSchedule?>(null);
            }
        }

        /// <inheritdoc />
        public Task<EnumerationResult<SnapshotSchedule>> EnumerateSchedulesAsync(string containerId, int maxResults, string? continuationToken, int skip, CancellationToken token = default)
        {
            maxResults = Math.Clamp(maxResults, 1, 1000);
            skip = Math.Max(0, skip);
            List<SnapshotSchedule> all = new List<SnapshotSchedule>();
            lock (_Sync)
            {
                foreach (SnapshotSchedule s in _Schedules.Values)
                {
                    if (String.Equals(s.ContainerId, containerId, StringComparison.Ordinal)) all.Add(Copy(s));
                }
            }
            all.Sort((a, b) => String.CompareOrdinal(a.Name, b.Name));
            List<SnapshotSchedule> after = continuationToken == null ? all : all.FindAll(s => String.CompareOrdinal(s.Name, continuationToken) > 0);
            List<SnapshotSchedule> page = after.GetRange(Math.Min(skip, after.Count), Math.Min(maxResults, Math.Max(0, after.Count - skip)));
            EnumerationResult<SnapshotSchedule> result = new EnumerationResult<SnapshotSchedule> { MaxResults = maxResults, TotalRecords = all.Count, Objects = page };
            long remaining = after.Count - skip - page.Count;
            result.RecordsRemaining = remaining > 0 ? remaining : 0;
            result.EndOfResults = remaining <= 0;
            if (!result.EndOfResults && page.Count > 0) result.ContinuationToken = page[page.Count - 1].Name;
            result.EndUtc = DateTime.UtcNow;
            return Task.FromResult(result);
        }

        /// <inheritdoc />
        public Task<bool> DeleteScheduleAsync(string id, CancellationToken token = default)
        {
            lock (_Sync)
            {
                return Task.FromResult(_Schedules.Remove(id));
            }
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<SnapshotSchedule>> ListDueSchedulesAsync(DateTime nowUtc, CancellationToken token = default)
        {
            List<SnapshotSchedule> due = new List<SnapshotSchedule>();
            lock (_Sync)
            {
                foreach (SnapshotSchedule s in _Schedules.Values)
                {
                    if (s.Enabled && s.NextRunUtc.HasValue && s.NextRunUtc.Value <= nowUtc) due.Add(Copy(s));
                }
            }
            due.Sort((a, b) => Nullable.Compare(a.NextRunUtc, b.NextRunUtc));
            if (due.Count > 100) due.RemoveRange(100, due.Count - 100);
            return Task.FromResult<IReadOnlyList<SnapshotSchedule>>(due);
        }

        /// <inheritdoc />
        public Task<ReleasedDelete?> ClaimScheduleRunAsync(string id, DateTime expectedNextRunUtc, DateTime? nextRunUtc, JobCreate job, CancellationToken token = default)
        {
            lock (_Sync)
            {
                if (!_Schedules.TryGetValue(id, out SnapshotSchedule? s) || s.NextRunUtc != expectedNextRunUtc) return Task.FromResult<ReleasedDelete?>(null);
                s.NextRunUtc = nextRunUtc;
                s.LastRunUtc = DateTime.UtcNow;
                s.LastUpdateUtc = DateTime.UtcNow;
                return Task.FromResult<ReleasedDelete?>(new ReleasedDelete(Array.Empty<Extent>(), null));
            }
        }

        /// <inheritdoc />
        public Task RecordScheduleRunAsync(string id, string? snapshotId, string? error, CancellationToken token = default)
        {
            lock (_Sync)
            {
                if (_Schedules.TryGetValue(id, out SnapshotSchedule? s))
                {
                    if (snapshotId != null) s.LastSnapshotId = snapshotId;
                    s.LastError = error;
                    s.LastUpdateUtc = DateTime.UtcNow;
                }
            }
            return Task.CompletedTask;
        }

        #endregion

        #region Public-Methods-Clones

        /// <inheritdoc />
        public Task CreateCloneAsync(CloneRecord clone, CancellationToken token = default)
        {
            if (clone == null) throw new ArgumentNullException(nameof(clone));
            lock (_Sync)
            {
                CloneRecord copy = Copy(clone);
                copy.LastUpdateUtc = DateTime.UtcNow;
                _Clones[copy.ContainerId] = copy;
            }
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public async Task<JobCreateResult?> CreateCloneAsync(CloneRecord clone, JobCreate job, CancellationToken token = default)
        {
            await CreateCloneAsync(clone, token).ConfigureAwait(false);
            return null;
        }

        /// <inheritdoc />
        public async Task<ReleasedDelete?> DeleteAsync(string id, JobCreate job, CancellationToken token = default)
        {
            // Memory mode keeps no manifest, and the payloads went with the entries: nothing is left for a job.
            IReadOnlyList<Extent>? released = await DeleteAsync(id, token).ConfigureAwait(false);
            return released == null ? null : new ReleasedDelete(released, null);
        }

        /// <inheritdoc />
        public Task<CloneRecord?> ReadCloneAsync(string containerId, CancellationToken token = default)
        {
            lock (_Sync)
            {
                return Task.FromResult(_Clones.TryGetValue(containerId, out CloneRecord? c) ? Copy(c) : null);
            }
        }

        /// <inheritdoc />
        public Task UpdateCloneAsync(CloneRecord clone, CancellationToken token = default)
        {
            if (clone == null) throw new ArgumentNullException(nameof(clone));
            lock (_Sync)
            {
                if (_Clones.TryGetValue(clone.ContainerId, out CloneRecord? c) && c.State == CloneStateEnum.Copying)
                {
                    c.State = clone.State;
                    c.TotalObjects = clone.TotalObjects;
                    c.CopiedObjects = clone.CopiedObjects;
                    c.CopiedBytes = clone.CopiedBytes;
                    c.FailedObjects = clone.FailedObjects;
                    c.Error = clone.Error;
                    c.CompletedUtc = clone.CompletedUtc;
                    c.LastUpdateUtc = DateTime.UtcNow;
                }
            }
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<CloneRecord>> ListClonesOfAsync(string sourceContainerId, CancellationToken token = default)
        {
            List<CloneRecord> list = new List<CloneRecord>();
            lock (_Sync)
            {
                foreach (CloneRecord c in _Clones.Values)
                {
                    if (String.Equals(c.SourceContainerId, sourceContainerId, StringComparison.Ordinal)) list.Add(Copy(c));
                }
            }
            list.Sort((a, b) => b.CreatedUtc.CompareTo(a.CreatedUtc));
            if (list.Count > 1000) list.RemoveRange(1000, list.Count - 1000);
            return Task.FromResult<IReadOnlyList<CloneRecord>>(list);
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<CloneRecord>> ListStaleClonesAsync(TimeSpan unchangedFor, CancellationToken token = default)
        {
            DateTime cutoff = DateTime.UtcNow - unchangedFor;
            List<CloneRecord> list = new List<CloneRecord>();
            lock (_Sync)
            {
                foreach (CloneRecord c in _Clones.Values)
                {
                    if (c.State == CloneStateEnum.Copying && c.LastUpdateUtc < cutoff) list.Add(Copy(c));
                }
            }
            list.Sort((a, b) => a.LastUpdateUtc.CompareTo(b.LastUpdateUtc));
            return Task.FromResult<IReadOnlyList<CloneRecord>>(list);
        }

        /// <inheritdoc />
        public Task ForgetContainerAsync(string containerId, CancellationToken token = default)
        {
            lock (_Sync)
            {
                _Clones.Remove(containerId);
                List<string> drop = new List<string>();
                foreach (SnapshotSchedule s in _Schedules.Values)
                {
                    if (String.Equals(s.ContainerId, containerId, StringComparison.Ordinal)) drop.Add(s.Id);
                }
                foreach (string id in drop) _Schedules.Remove(id);
            }
            return Task.CompletedTask;
        }

        #endregion

        #region Private-Methods

        /// <summary>
        /// Copy one entry for a capture, under the container gate's write side: a string shares its immutable payload, a
        /// structured value is deep-copied into the snapshot file format.
        /// </summary>
        private Copied? CopyEntry(Snapshot snapshot, MemoryEntry entry, ExtentStateEnum state, long seq, List<string> warnings)
        {
            Extent metadata = entry.ToExtent();
            BackupObjectRecord record = BackupObjectRecord.FromExtent(metadata, snapshot.ContainerName);
            record.State = state;
            record.IsDeleteMarker = false;
            record.VersionSequence = seq;
            record.LiveExtentId = entry.ExtentId;
            record.StorageDriver = StorageDriverTypeEnum.Memory;

            string fileId = IdGenerator.GenerateExtentId();
            string location = LocationPrefix + snapshot.Id + "/" + fileId;
            MemoryPayload payload;
            string sha256;
            string md5;
            if (entry.Value is MemoryStringValue text)
            {
                if (metadata.ContentForm == ContentFormEnum.Inline || metadata.ContentForm == ContentFormEnum.Pieces)
                {
                    // FP4.5: inline content and piece lists are captured as they are. An inline string carries its bytes; a
                    // piece list's pieces each hold the immutable payload they read, which the snapshot shares, so neither
                    // needs a file of its own.
                    record.InlineContent = metadata.ContentForm == ContentFormEnum.Inline ? (metadata.InlineContent ?? Array.Empty<byte>()) : null;
                    record.HeldPieces = metadata.ContentForm == ContentFormEnum.Pieces ? (metadata.StoredPieces ?? new List<ContentPiece>()) : null;
                    record.FileExtentId = String.Empty;
                    record.StorageLocation = String.Empty;
                    return new Copied(record, null);
                }
                if (text.Payload == null)
                {
                    warnings.Add("Key '" + RedisKeyCodec.Display(entry.Key) + "' has no payload in memory; it is not in the snapshot.");
                    return null;
                }
                payload = text.Payload;
                sha256 = text.Sha256;
                md5 = text.Md5;
                record.SizeBytes = text.Length;
                record.FileBytes = text.Length;
                record.Sha256 = sha256;
                record.Md5 = md5;
            }
            else
            {
                ValueEnvelope? value = MemoryValueOperations.ToEnvelope(entry.Value);
                if (value == null)
                {
                    warnings.Add("Key '" + RedisKeyCodec.Display(entry.Key) + "' is a " + entry.ValueType + " that cannot be copied for a snapshot; it is not in it.");
                    return null;
                }
                value.Count = value.PresentCount();
                byte[] encoded = ValueSnapshotCodec.Encode(value);
                payload = MemoryPayload.FromBytes(encoded);
                sha256 = Convert.ToHexString(SHA256.HashData(encoded)).ToLowerInvariant();
                md5 = Convert.ToHexString(MD5.HashData(encoded)).ToLowerInvariant();
                record.FileBytes = encoded.Length;
                record.Sha256 = sha256;
            }

            // The string's own extent stays its identifier (rollback compares it with the live row); the copy is the file.
            record.FileExtentId = fileId;
            record.StorageLocation = location;
            if (record.ValueType != ValueTypeEnum.String) record.ExtentId = fileId;

            ExtentHeader header = new ExtentHeader
            {
                ExtentId = fileId,
                ContainerId = snapshot.ContainerId,
                ContainerName = snapshot.ContainerName,
                ContentType = record.ContentType,
                SizeBytes = payload.Length,
                Sha256 = sha256,
                Md5 = md5,
                Etag = record.Etag,
                Object = entry.MetadataObject,
                CreatedUtc = record.CreatedUtc,
                ValueType = record.ValueType,
                Version = record.Version,
                MemberCount = record.MemberCount,
                MemberBytes = record.MemberBytes,
                EncodingHint = record.EncodingHint,
                SourceExtentId = entry.ExtentId,
                VersionId = record.VersionId,
                Attributes = ObjectAttributes.CloneOrNull(record.Attributes),
                FormatVersion = record.ValueType == ValueTypeEnum.String ? ExtentFormatConstants.StringFormatVersion : ExtentFormatConstants.FormatVersion
            };
            MemoryPayloadRecord stored = new MemoryPayloadRecord(location, RecordContainerId, null, header, payload, 0, md5, sha256, DateTime.UtcNow);
            return new Copied(record, stored);
        }

        private IReadOnlyList<BackupObjectRecord> Entries(string snapshotId)
        {
            lock (_Sync)
            {
                return _Snapshots.TryGetValue(snapshotId, out Held? held) ? held.Entries : Array.Empty<BackupObjectRecord>();
            }
        }

        private IReadOnlyList<BackupObjectRecord> ListingView(string snapshotId)
        {
            lock (_Sync)
            {
                return _Snapshots.TryGetValue(snapshotId, out Held? held) ? held.Listing : Array.Empty<BackupObjectRecord>();
            }
        }

        private List<BackupObjectRecord> EntriesOf(string snapshotId, string key)
        {
            IReadOnlyList<BackupObjectRecord> entries = Entries(snapshotId);
            List<BackupObjectRecord> result = new List<BackupObjectRecord>();
            for (int i = LowerBound(entries, key); i < entries.Count && String.Equals(entries[i].Key, key, StringComparison.Ordinal); i++) result.Add(entries[i]);
            return result;
        }

        /// <summary>
        /// The first index whose key is at or after <paramref name="key"/> in entries ordered by key.
        /// </summary>
        private static int LowerBound(IReadOnlyList<BackupObjectRecord> entries, string key)
        {
            int lo = 0;
            int hi = entries.Count;
            while (lo < hi)
            {
                int mid = lo + ((hi - lo) / 2);
                if (RedisKeyComparer.Instance.Compare(entries[mid].Key, key) < 0) lo = mid + 1;
                else hi = mid;
            }
            return lo;
        }

        private static bool Matches(BackupObjectRecord r, string? prefix, bool currentOnly)
        {
            if (currentOnly && (r.State != ExtentStateEnum.Active || r.IsDeleteMarker)) return false;
            return String.IsNullOrEmpty(prefix) || RedisKeyCodec.StartsWith(r.Key, prefix);
        }

        private static string EncodePosition(string key, long seq)
        {
            return RedisKeyCodec.ToBase64(key) + "." + seq.ToString(CultureInfo.InvariantCulture);
        }

        private static (string? Key, long Seq) DecodePosition(string? token)
        {
            if (String.IsNullOrEmpty(token)) return (null, 0);
            int dot = token.LastIndexOf('.');
            if (dot < 0 || !long.TryParse(token.AsSpan(dot + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out long seq) || !RedisKeyCodec.TryFromBase64(token.Substring(0, dot), out string? key) || key == null)
                throw new ArgumentException("The continuation token is not valid.");
            return (key, seq);
        }

        private static Snapshot Copy(Snapshot s)
        {
            return new Snapshot
            {
                Id = s.Id,
                ContainerId = s.ContainerId,
                ContainerName = s.ContainerName,
                Name = s.Name,
                Description = s.Description,
                State = s.State,
                Kind = s.Kind,
                NodeId = s.NodeId,
                AsOfUtc = s.AsOfUtc,
                CompletedUtc = s.CompletedUtc,
                ExpiresUtc = s.ExpiresUtc,
                ObjectCount = s.ObjectCount,
                VersionCount = s.VersionCount,
                TotalBytes = s.TotalBytes,
                ExclusiveBytes = s.ExclusiveBytes,
                ExclusiveBytesUtc = s.ExclusiveBytesUtc,
                ScheduleId = s.ScheduleId,
                CaptureStallMs = s.CaptureStallMs,
                Error = s.Error,
                CreatedUtc = s.CreatedUtc,
                LastUpdateUtc = s.LastUpdateUtc
            };
        }

        private static SnapshotSchedule Copy(SnapshotSchedule s)
        {
            return new SnapshotSchedule
            {
                Id = s.Id,
                ContainerId = s.ContainerId,
                ContainerName = s.ContainerName,
                Name = s.Name,
                Cron = s.Cron,
                KeepLast = s.KeepLast,
                KeepHourly = s.KeepHourly,
                KeepDaily = s.KeepDaily,
                KeepWeekly = s.KeepWeekly,
                Enabled = s.Enabled,
                NextRunUtc = s.NextRunUtc,
                LastRunUtc = s.LastRunUtc,
                LastSnapshotId = s.LastSnapshotId,
                LastError = s.LastError,
                CreatedUtc = s.CreatedUtc,
                LastUpdateUtc = s.LastUpdateUtc
            };
        }

        private static CloneRecord Copy(CloneRecord c)
        {
            return new CloneRecord
            {
                ContainerId = c.ContainerId,
                ContainerName = c.ContainerName,
                SourceContainerId = c.SourceContainerId,
                SourceContainerName = c.SourceContainerName,
                SourceSnapshotId = c.SourceSnapshotId,
                SourceSnapshotName = c.SourceSnapshotName,
                ImplicitSnapshot = c.ImplicitSnapshot,
                KeepSnapshot = c.KeepSnapshot,
                State = c.State,
                TotalObjects = c.TotalObjects,
                CopiedObjects = c.CopiedObjects,
                CopiedBytes = c.CopiedBytes,
                FailedObjects = c.FailedObjects,
                Error = c.Error,
                NodeId = c.NodeId,
                CreatedUtc = c.CreatedUtc,
                CompletedUtc = c.CompletedUtc,
                LastUpdateUtc = c.LastUpdateUtc
            };
        }

        #endregion

        #region Private-Classes

        private sealed class Copied
        {
            internal readonly BackupObjectRecord Record;
            internal readonly MemoryPayloadRecord? Stored;

            internal Copied(BackupObjectRecord record, MemoryPayloadRecord? stored)
            {
                Record = record;
                Stored = stored;
            }
        }

        /// <summary>
        /// A hold that has nothing to release.
        /// </summary>
        private sealed class NoHold : IAsyncDisposable
        {
            public ValueTask DisposeAsync()
            {
                return ValueTask.CompletedTask;
            }
        }

        private sealed class Held
        {
            internal readonly Snapshot Model;
            internal IReadOnlyList<BackupObjectRecord> Entries = Array.Empty<BackupObjectRecord>();
            internal IReadOnlyList<BackupObjectRecord> Listing = Array.Empty<BackupObjectRecord>();
            internal List<string> Locations = new List<string>();
            internal long ChargedBytes = 0;
            internal MemorySnapshotContent? Content = null;
            internal string? SearchCatalog = null;
            internal Dictionary<long, string> Folders = new Dictionary<long, string>();
            internal FsRootAttributes? Root = null;
            private List<KeyValuePair<UInt128, BackupObjectRecord>>? _ByHash = null;

            internal Held(Snapshot model)
            {
                Model = model;
            }

            internal void SetEntries(List<BackupObjectRecord> entries, List<string> locations, long chargedBytes)
            {
                // Captured in key order, oldest version first within a key; the listing view is newest first within a key.
                Entries = entries;
                List<BackupObjectRecord> listing = new List<BackupObjectRecord>(entries.Count);
                int i = 0;
                while (i < entries.Count)
                {
                    int j = i;
                    while (j < entries.Count && String.Equals(entries[j].Key, entries[i].Key, StringComparison.Ordinal)) j++;
                    for (int k = j - 1; k >= i; k--) listing.Add(entries[k]);
                    i = j;
                }
                Listing = listing;
                Locations = locations;
                ChargedBytes = chargedBytes;
                _ByHash = null;
            }

            // Built when a file client first needs it; the entries of a snapshot never change once they are set.
            internal List<KeyValuePair<UInt128, BackupObjectRecord>> ByHash()
            {
                return _ByHash ??= HashIndex(Entries);
            }

            internal List<string> ClearEntries()
            {
                List<string> drop = Locations;
                Entries = Array.Empty<BackupObjectRecord>();
                Listing = Array.Empty<BackupObjectRecord>();
                Locations = new List<string>();
                ChargedBytes = 0;
                Folders = new Dictionary<long, string>();
                _ByHash = null;
                Content = null;
                return drop;
            }
        }

        #endregion
    }
}
