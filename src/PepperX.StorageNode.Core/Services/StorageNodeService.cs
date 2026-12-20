namespace PepperX.StorageNode.Core.Services
{
    using System;
    using System.Buffers;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Linq;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.StorageNode.Core.Enums;
    using PepperX.StorageNode.Core.Format;
    using PepperX.StorageNode.Core.Models;
    using PepperX.StorageNode.Core.Settings;
    using PepperX.StorageNode.Core.Telemetry;
    using PepperX.StorageNode.Core.Volumes;
    using SyslogLogging;

    /// <summary>
    /// A storage node: stores, serves, checks, and lists shards on its volumes. It knows nothing of containers, objects, or other storage
    /// nodes. Hosted by the storage node process, or by a controller in its own process. Thread-safe.
    /// </summary>
    public sealed class StorageNodeService : IDisposable, IAsyncDisposable
    {
        /// <summary>
        /// Identifier of the storage node.
        /// </summary>
        public string StorageNodeId { get; }

        /// <summary>
        /// New for each instance. Tells whether shards that were not flushed may be lost.
        /// </summary>
        public string BootId { get; } = Guid.NewGuid().ToString("N");

        /// <summary>
        /// Whether the inventory is complete.
        /// </summary>
        public bool IsInventoryReady => _Inventory.IsReady;

        private const string _Header = "[StorageNode] ";
        private const int _MaxFindings = 10000;
        private const int _FindingsPerStatus = 100;
        private const int _MaxBadChunks = 100;
        private static readonly TimeSpan _ScrubCheckInterval = TimeSpan.FromMinutes(1);
        private static readonly PrettyId.IdGenerator _Ids = new PrettyId.IdGenerator();
        private readonly StorageNodeSettings _Settings;
        private readonly LoggingModule? _Logging;
        private readonly List<IShardVolume> _Volumes;
        private readonly ShardInventory _Inventory = new ShardInventory();
        private readonly ConcurrentDictionary<ShardId, ShardWriteTicket> _Writing = new ConcurrentDictionary<ShardId, ShardWriteTicket>();
        private readonly object _FindingsLock = new object();
        private readonly Dictionary<ShardId, ShardFinding> _Findings = new Dictionary<ShardId, ShardFinding>();
        private readonly Dictionary<IShardVolume, ScrubStatus> _Scrubs = new Dictionary<IShardVolume, ScrubStatus>();
        private readonly CancellationTokenSource _Stop = new CancellationTokenSource();
        private readonly DateTime _StartedUtc = DateTime.UtcNow;
        private readonly Task _Scan;
        private readonly List<Task> _Background = new List<Task>();
        private int _IsDisposed = 0;

        /// <summary>
        /// Open the volumes and start the storage node. Shards can be written and read at once. The inventory is built in the background.
        /// </summary>
        /// <param name="settings">Settings.</param>
        /// <param name="logging">Logging, or null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="settings"/> is null.</exception>
        /// <exception cref="InvalidOperationException">The volumes do not belong together, or one is missing.</exception>
        /// <exception cref="IOException">A volume cannot be used.</exception>
        public StorageNodeService(StorageNodeSettings settings, LoggingModule? logging = null)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Logging = logging;
            if (settings.Backend == StorageBackendEnum.Memory)
            {
                StorageNodeId = settings.StorageNodeId ?? GenerateId(StorageNodeConstants.StorageNodeIdPrefix);
                long limit = settings.Memory.MaxMemoryBytes > 0 ? settings.Memory.MaxMemoryBytes : GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 4 * 3;
                _Volumes = new List<IShardVolume> { new MemoryShardVolume(GenerateId(StorageNodeConstants.VolumeIdPrefix), limit) };
            }
            else
            {
                StorageNodeVolumes volumes = StorageNodeVolumes.Open(settings, logging);
                StorageNodeId = volumes.StorageNodeId;
                _Volumes = volumes.Volumes;
            }
            foreach (IShardVolume volume in _Volumes) _Scrubs[volume] = new ScrubStatus { CompletedUtc = (volume as DiskShardVolume)?.Label.LastScrubUtc };
            _Logging?.Info(_Header + StorageNodeId + " started with " + _Volumes.Count + " volume(s): " + String.Join(", ", _Volumes.Select(v => v.VolumeId + " at " + v.Path)));
            _Scan = Task.Run(() => Scan(_Stop.Token));
            StorageNodeTelemetry.Add(this);
            foreach (DiskShardVolume volume in _Volumes.OfType<DiskShardVolume>()) _Background.Add(Task.Run(() => ScrubWhenDueAsync(volume, _Stop.Token)));
        }

        /// <summary>
        /// Generate an identifier that sorts by time.
        /// </summary>
        /// <param name="prefix">Prefix.</param>
        /// <returns>Identifier.</returns>
        public static string GenerateId(string prefix)
        {
            return _Ids.GenerateKSortable(prefix, 24);
        }

        /// <summary>
        /// Wait until the inventory is complete.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public Task WaitForInventoryAsync(CancellationToken token = default)
        {
            return _Scan.WaitAsync(token);
        }

        /// <summary>
        /// State of the storage node.
        /// </summary>
        /// <returns>State.</returns>
        public StorageNodeStatus GetStatus()
        {
            StorageNodeStatus status = new StorageNodeStatus
            {
                StorageNodeId = StorageNodeId,
                BootId = BootId,
                Hostname = Environment.MachineName,
                Version = typeof(StorageNodeService).Assembly.GetName().Version?.ToString(3) ?? "0.0.0",
                Backend = _Settings.Backend,
                FailureDomain = new FailureDomain { Zone = NameOr(_Settings.FailureDomain.Zone, "default"), Rack = NameOr(_Settings.FailureDomain.Rack, "default"), Host = NameOr(_Settings.FailureDomain.Host, Environment.MachineName) },
                StartedUtc = _StartedUtc,
                InventoryReady = _Inventory.IsReady,
                Settings = CurrentSettings()
            };
            foreach (IShardVolume volume in _Volumes)
            {
                CheckPresence(volume);
                long used = _Inventory.BytesOf(volume);
                status.Volumes.Add(new VolumeStatus
                {
                    Id = volume.VolumeId,
                    Path = volume.Path,
                    Health = volume.Health,
                    HealthReason = volume.HealthReason,
                    ShardCount = _Inventory.CountOf(volume),
                    TotalBytes = volume.CapacityBytes,
                    UsedBytes = used,
                    FreeBytes = volume.FreeBytes,
                    ReservedBytes = volume.ReservedBytes,
                    ErrorCount = volume.ErrorCount,
                    Scrub = ScrubOf(volume, used)
                });
            }
            lock (_FindingsLock)
            {
                status.Findings = _Findings.Values.OrderBy(f => f.FoundUtc).Take(_FindingsPerStatus).ToList();
                status.FindingsRemaining = _Findings.Count - status.Findings.Count;
            }
            return status;
        }

        /// <summary>
        /// Start to write a shard.
        /// </summary>
        /// <param name="head">What the shard is.</param>
        /// <param name="volumeId">Volume, or null to choose one.</param>
        /// <param name="deferFlush">Whether the shard reaches the disk only with <see cref="FlushAsync"/>.</param>
        /// <returns>Writer.</returns>
        /// <exception cref="StorageNodeException">The shard exists, or no volume can take it.</exception>
        public IShardWriter OpenWrite(ShardHead head, string? volumeId, bool deferFlush)
        {
            ArgumentNullException.ThrowIfNull(head);
            try
            {
                head.ValidateForWrite();
            }
            catch (InvalidDataException e)
            {
                throw new StorageNodeException(StorageNodeErrorEnum.BadRequest, e.Message, e);
            }
            ShardId id = head.ToId();
            IShardVolume volume = ChooseVolume(volumeId);
            ShardWriteTicket ticket = new ShardWriteTicket();
            if (_Inventory.Find(id) != null || !_Writing.TryAdd(id, ticket))
                throw new StorageNodeException(StorageNodeErrorEnum.Conflict, "Shard " + Describe(id) + " already exists. Compare it with HEAD, or write a higher generation.");
            return volume.Create(head, deferFlush, entry => Publish(id, volume, ticket, entry, deferFlush), _ => _Writing.TryRemove(id, out ShardWriteTicket? _));
        }

        /// <summary>
        /// Open a range of a shard's body.
        /// </summary>
        /// <param name="id">Shard.</param>
        /// <param name="offset">First byte.</param>
        /// <param name="count">Number of bytes. Below 0 means up to the end.</param>
        /// <returns>Content.</returns>
        /// <exception cref="StorageNodeException">The shard is missing or damaged, or the range starts after its end.</exception>
        public ShardContent OpenRead(ShardId id, long offset, long count)
        {
            return OpenRead(id, _ => offset, _ => count);
        }

        /// <summary>
        /// Open whole chunks of a shard.
        /// </summary>
        /// <param name="id">Shard.</param>
        /// <param name="firstChunk">First chunk.</param>
        /// <param name="chunkCount">Number of chunks. Below 0 means up to the end.</param>
        /// <returns>Content.</returns>
        /// <exception cref="StorageNodeException">The shard is missing or damaged, or the range starts after its end.</exception>
        public ShardContent OpenReadChunks(ShardId id, int firstChunk, int chunkCount)
        {
            if (firstChunk < 0) throw new StorageNodeException(StorageNodeErrorEnum.BadRequest, "firstChunk is below 0; send 0 or more.");
            return OpenRead(id, chunkBytes => (long)firstChunk * chunkBytes, chunkBytes => chunkCount < 0 ? -1 : (long)chunkCount * chunkBytes);
        }

        /// <summary>
        /// Delete a shard, or stop its write.
        /// </summary>
        /// <param name="id">Shard.</param>
        /// <returns>Whether it was there.</returns>
        /// <exception cref="StorageNodeException">The volume does not let go of it.</exception>
        public bool Delete(ShardId id)
        {
            ArgumentNullException.ThrowIfNull(id);
            if (_Writing.TryGetValue(id, out ShardWriteTicket? ticket))
            {
                lock (ticket.Lock) ticket.IsCancelled = true;
            }
            ShardRecord? record = _Inventory.Find(id);
            bool isReady = _Inventory.IsReady;
            _Inventory.Remove(id);
            try
            {
                bool wasThere = false;
                if (record != null) wasThere = record.Volume!.Delete(id);
                else if (!isReady) foreach (IShardVolume volume in _Volumes) wasThere |= volume.Delete(id);
                lock (_FindingsLock) _Findings.Remove(id);
                if (wasThere) StorageNodeTelemetry.ShardsDeleted.Add(1);
                return wasThere;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                if (record != null) _Inventory.Add(new ShardRecord(id, record.Volume, record.SizeBytes, record.WrittenUtc, record.IsFlushed ?? false));
                record?.Volume!.CountError("A delete failed: " + e.Message, false);
                throw new StorageNodeException(StorageNodeErrorEnum.InternalError, "Shard " + Describe(id) + " could not be deleted: " + e.Message, e);
            }
        }

        /// <summary>
        /// Put shards on disk that were written with a deferred flush.
        /// </summary>
        /// <param name="ids">Shards.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One result for each shard, in order.</returns>
        public async Task<List<ShardFlushResult>> FlushAsync(IReadOnlyList<ShardId> ids, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(ids);
            ShardFlushResult[] results = new ShardFlushResult[ids.Count];
            Dictionary<ShardId, ShardRecord> records = new Dictionary<ShardId, ShardRecord>();
            for (int i = 0; i < ids.Count; i++)
            {
                results[i] = new ShardFlushResult { ExtentId = ids[i].ExtentId, ShardIndex = ids[i].Index, Generation = ids[i].Generation };
                ShardRecord? record = _Inventory.Find(ids[i]);
                if (record == null) results[i].Outcome = ShardFlushOutcomeEnum.Missing;
                else if (record.IsFlushed == false) records[ids[i]] = record;
                else if (record.IsFlushed == null)
                {
                    results[i].Outcome = ShardFlushOutcomeEnum.Failed;
                    results[i].Error = "The storage node has restarted since the shard was written, and cannot know whether it is complete on disk.";
                }
            }
            ConcurrentDictionary<ShardId, string> errors = new ConcurrentDictionary<ShardId, string>();
            await Task.WhenAll(records.Values.GroupBy(r => r.Volume!).Select(group => group.Key.FlushAsync(group.Select(r => r.Id).ToList(), (id, error) =>
            {
                if (error == null)
                {
                    records[id].IsFlushed = true;
                    return;
                }
                // A second flush would succeed without the lost pages, so the shard is given up.
                errors[id] = error.Message;
                group.Key.CountError("A flush failed: " + error.Message, true);
                _Inventory.Remove(id);
                try
                {
                    group.Key.Delete(id);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    _Logging?.Warn(_Header + "shard " + id + " could not be deleted after its flush failed: " + e.Message);
                }
            }, token))).ConfigureAwait(false);
            foreach (ShardFlushResult result in results)
            {
                if (!errors.TryGetValue(new ShardId(result.ExtentId, result.ShardIndex, result.Generation), out string? error)) continue;
                result.Outcome = ShardFlushOutcomeEnum.Failed;
                result.Error = error;
            }
            return results.ToList();
        }

        /// <summary>
        /// Read shards in full and check them. Damage becomes a finding too.
        /// </summary>
        /// <param name="ids">Shards.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One result for each shard, in order.</returns>
        public async Task<List<ShardVerifyResult>> VerifyAsync(IReadOnlyList<ShardId> ids, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(ids);
            List<ShardVerifyResult> results = new List<ShardVerifyResult>(ids.Count);
            foreach (ShardId id in ids) results.Add(await VerifyOneAsync(id, null, token).ConfigureAwait(false));
            return results;
        }

        /// <summary>
        /// List shards, ordered by extent, index, and generation.
        /// </summary>
        /// <param name="query">Which ones.</param>
        /// <returns>Page.</returns>
        /// <exception cref="StorageNodeException">The inventory is not complete yet, or the token is malformed.</exception>
        public ShardInventoryPage ListInventory(ShardInventoryQuery query)
        {
            ArgumentNullException.ThrowIfNull(query);
            if (!_Inventory.IsReady) throw new StorageNodeException(StorageNodeErrorEnum.InventoryNotReady, "The inventory is being rebuilt. Retry after 5 seconds.");
            ShardId? position = null;
            if (!String.IsNullOrEmpty(query.ContinuationToken)) position = ShardId.TryParse(query.ContinuationToken) ?? throw new StorageNodeException(StorageNodeErrorEnum.BadRequest, "The continuation token is not valid; send the one from the previous page.");
            IShardVolume? volume = String.IsNullOrEmpty(query.VolumeId) ? null : FindVolume(query.VolumeId);
            List<ShardRecord> records = _Inventory.After(position, query.MaxResults + 1, volume, query.CreatedBeforeUtc);
            bool hasMore = records.Count > query.MaxResults;
            if (hasMore) records.RemoveAt(records.Count - 1);
            long total = hasMore || position == null ? _Inventory.CountAfter(position, volume, query.CreatedBeforeUtc) : records.Count;
            return new ShardInventoryPage
            {
                MaxResults = query.MaxResults,
                ContinuationToken = hasMore ? records[records.Count - 1].Id.ToString() : null,
                EndOfResults = !hasMore,
                TotalRecords = total,
                RecordsRemaining = hasMore ? Math.Max(1, total - records.Count) : 0,
                Objects = records.Select(r => new ShardInventoryEntry { ExtentId = r.Id.ExtentId, ShardIndex = r.Id.Index, Generation = r.Id.Generation, VolumeId = r.Volume!.VolumeId, FileSizeBytes = r.SizeBytes, LastWriteUtc = r.WrittenUtc }).ToList()
            };
        }

        /// <summary>
        /// Drop findings that a controller has recorded.
        /// </summary>
        /// <param name="findingIds">Findings. Unknown ones are ignored.</param>
        /// <returns>Number of findings dropped.</returns>
        public int AcknowledgeFindings(IReadOnlyCollection<string> findingIds)
        {
            ArgumentNullException.ThrowIfNull(findingIds);
            HashSet<string> ids = new HashSet<string>(findingIds, StringComparer.Ordinal);
            lock (_FindingsLock)
            {
                List<ShardId> known = _Findings.Where(f => ids.Contains(f.Value.Id)).Select(f => f.Key).ToList();
                foreach (ShardId id in known) _Findings.Remove(id);
                return known.Count;
            }
        }

        /// <summary>
        /// Change settings while the storage node runs. They last until it starts again.
        /// </summary>
        /// <param name="settings">Settings. Null ones stay as they are.</param>
        /// <returns>Settings after the change.</returns>
        /// <exception cref="StorageNodeException">A value is out of range, and nothing was changed.</exception>
        public StorageNodeRuntimeSettings UpdateSettings(StorageNodeRuntimeSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            if (settings.ScrubIntervalHours is < 1 or > 8760) throw new StorageNodeException(StorageNodeErrorEnum.BadRequest, "ScrubIntervalHours is " + settings.ScrubIntervalHours + "; send 1 to 8760.");
            if (settings.ScrubBytesPerSecond is < 1048576 or > 10737418240) throw new StorageNodeException(StorageNodeErrorEnum.BadRequest, "ScrubBytesPerSecond is " + settings.ScrubBytesPerSecond + "; send 1048576 to 10737418240.");
            if (settings.Changes(CurrentSettings()))
            {
                if (settings.ScrubIntervalHours.HasValue) _Settings.Scrub.IntervalHours = settings.ScrubIntervalHours.Value;
                if (settings.ScrubBytesPerSecond.HasValue) _Settings.Scrub.BytesPerSecond = settings.ScrubBytesPerSecond.Value;
                _Logging?.Info(_Header + "a controller set scrubbing to every " + _Settings.Scrub.IntervalHours + " hours and " + _Settings.Scrub.BytesPerSecond + " bytes per second");
            }
            return CurrentSettings();
        }

        /// <summary>
        /// Scrub every disk volume now, whether it is due or not.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task ScrubAsync(CancellationToken token = default)
        {
            await _Scan.WaitAsync(token).ConfigureAwait(false);
            foreach (DiskShardVolume volume in _Volumes.OfType<DiskShardVolume>()) await ScrubAsync(volume, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _IsDisposed, 1) != 0) return;
            StorageNodeTelemetry.Remove(this);
            await _Stop.CancelAsync().ConfigureAwait(false);
            _Background.Add(_Scan);
            foreach (Task task in _Background)
            {
                try
                {
                    await task.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
            }
            foreach (IShardVolume volume in _Volumes) volume.Dispose();
            _Stop.Dispose();
        }

        private ShardContent OpenRead(ShardId id, Func<int, long> offset, Func<int, long> count)
        {
            ArgumentNullException.ThrowIfNull(id);
            ShardRecord? record = _Inventory.Find(id);
            ShardContent? content = null;
            try
            {
                if (record != null) content = record.Volume!.Open(id, offset, count);
                else if (!_Inventory.IsReady) content = _Volumes.Select(v => v.Open(id, offset, count)).FirstOrDefault(c => c != null);
            }
            catch (StorageNodeException e) when (e.Error == StorageNodeErrorEnum.ShardCorrupt)
            {
                Report(id, record?.Volume, FindingKindEnum.Corrupt, e.Message);
                throw;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                RequirePresence(id, record?.Volume);
                Report(id, record?.Volume, FindingKindEnum.Unreadable, e.Message);
                throw new StorageNodeException(StorageNodeErrorEnum.ShardCorrupt, "Shard " + Describe(id) + " cannot be read: " + e.Message, e);
            }
            if (content == null)
            {
                RequirePresence(id, record?.Volume);
                // A delete may have come in between, which is no finding.
                if (record != null && ReferenceEquals(_Inventory.Find(id), record)) ReportMissing(id, record.Volume!);
                throw new StorageNodeException(StorageNodeErrorEnum.NotFound, "Shard " + Describe(id) + " is not on this storage node.");
            }
            StorageNodeTelemetry.BytesRead.Add(content.Body.Length);
            if (content.Body is VerifiedBodyStream body)
                body.Failed = error => Report(id, record?.Volume, error.InnerException is IOException ? FindingKindEnum.Unreadable : FindingKindEnum.Corrupt, error.Message);
            return content;
        }

        private StorageNodeRuntimeSettings CurrentSettings()
        {
            return new StorageNodeRuntimeSettings { ScrubIntervalHours = _Settings.Scrub.IntervalHours, ScrubBytesPerSecond = _Settings.Scrub.BytesPerSecond };
        }

        private static string NameOr(string? value, string fallback)
        {
            return String.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
        }

        private bool CheckPresence(IShardVolume volume)
        {
            VolumeHealthEnum before = volume.Health;
            bool isPresent = volume.CheckPresence();
            if (!isPresent && before != VolumeHealthEnum.Failed) _Logging?.Error("[StorageNode] volume " + volume.VolumeId + " has failed: " + volume.HealthReason);
            else if (isPresent && before == VolumeHealthEnum.Failed) _Logging?.Info("[StorageNode] volume " + volume.VolumeId + " at " + volume.Path + " is back");
            return isPresent;
        }

        // A disk that is gone is one finding, its health, and not one for each shard.
        private void RequirePresence(ShardId id, IShardVolume? volume)
        {
            if (volume != null && !CheckPresence(volume)) throw new StorageNodeException(StorageNodeErrorEnum.Unavailable, "Shard " + Describe(id) + " cannot be read. " + volume.HealthReason);
        }

        private static string Describe(ShardId id)
        {
            return id.ExtentId + "/" + id.Index + "/" + id.Generation;
        }

        private IShardVolume FindVolume(string volumeId)
        {
            return _Volumes.Find(v => v.VolumeId == volumeId) ?? throw new StorageNodeException(StorageNodeErrorEnum.BadRequest, "Volume " + volumeId + " is not on this storage node; GET /v1.0/status lists its volumes.");
        }

        private IShardVolume ChooseVolume(string? volumeId)
        {
            if (volumeId != null)
            {
                IShardVolume named = FindVolume(volumeId);
                if (named.Health == VolumeHealthEnum.Failed) throw new StorageNodeException(StorageNodeErrorEnum.VolumeReadOnly, "Volume " + named.VolumeId + " has failed: " + named.HealthReason);
                if (named.Health != VolumeHealthEnum.Healthy) throw new StorageNodeException(StorageNodeErrorEnum.VolumeReadOnly, "Volume " + named.VolumeId + " is read-only after an I/O error: " + named.HealthReason + ".");
                if (named.FreeBytes <= 0) throw Full(named);
                return named;
            }
            // In proportion to free space, so that all volumes fill up at the same time.
            List<IShardVolume> healthy = _Volumes.Where(v => v.Health == VolumeHealthEnum.Healthy).ToList();
            if (healthy.Count == 0) throw new StorageNodeException(StorageNodeErrorEnum.VolumeReadOnly, "Every volume of this storage node has failed or is read-only after I/O errors.");
            double total = healthy.Sum(v => (double)v.FreeBytes);
            if (total <= 0) throw Full(healthy[0]);
            double point = Random.Shared.NextDouble() * total;
            foreach (IShardVolume volume in healthy)
            {
                point -= volume.FreeBytes;
                if (point <= 0) return volume;
            }
            return healthy[healthy.Count - 1];
        }

        private static StorageNodeException Full(IShardVolume volume)
        {
            return new StorageNodeException(StorageNodeErrorEnum.InsufficientStorage, "Volume " + volume.VolumeId + " has no bytes free after its reserve of " + volume.ReservedBytes + ".");
        }

        private void Publish(ShardId id, IShardVolume volume, ShardWriteTicket ticket, ShardInventoryEntry entry, bool deferFlush)
        {
            lock (ticket.Lock)
            {
                if (ticket.IsCancelled)
                {
                    volume.Delete(id);
                    throw new StorageNodeException(StorageNodeErrorEnum.Conflict, "Shard " + Describe(id) + " was deleted while it was written.");
                }
                _Inventory.Add(new ShardRecord(id, volume, entry.FileSizeBytes, entry.LastWriteUtc, !deferFlush));
            }
            StorageNodeTelemetry.ShardsWritten.Add(1);
            StorageNodeTelemetry.BytesWritten.Add(entry.FileSizeBytes);
        }

        private void Scan(CancellationToken token)
        {
            long start = Stopwatch.GetTimestamp();
            long count = 0;
            Parallel.ForEach(_Volumes, new ParallelOptions { CancellationToken = token }, volume =>
            {
                try
                {
                    foreach (ShardInventoryEntry entry in volume.Scan(token))
                    {
                        if (_Inventory.Add(new ShardRecord(entry.ToId(), volume, entry.FileSizeBytes, entry.LastWriteUtc, null))) Interlocked.Increment(ref count);
                    }
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    volume.CountError("The volume could not be read: " + e.Message, true);
                    _Logging?.Error(_Header + "volume " + volume.VolumeId + " at " + volume.Path + " could not be read: " + e.Message);
                }
            });
            _Inventory.EndScan();
            _Logging?.Info(_Header + "inventory of " + count + " shard(s) built in " + (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds + " ms");
        }

        private async Task ScrubWhenDueAsync(DiskShardVolume volume, CancellationToken token)
        {
            await _Scan.WaitAsync(token).ConfigureAwait(false);
            while (true)
            {
                DateTime last = volume.Label.LastScrubUtc ?? volume.Label.CreatedUtc;
                if (DateTime.UtcNow >= last.AddHours(_Settings.Scrub.IntervalHours))
                {
                    try
                    {
                        await ScrubAsync(volume, token).ConfigureAwait(false);
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                    {
                        _Logging?.Warn(_Header + "the scrub of volume " + volume.VolumeId + " stopped: " + e.Message);
                    }
                }
                await Task.Delay(_ScrubCheckInterval, token).ConfigureAwait(false);
            }
        }

        private async Task ScrubAsync(DiskShardVolume volume, CancellationToken token)
        {
            ScrubStatus status = _Scrubs[volume];
            lock (status)
            {
                if (status.StartedUtc != null) return;
                status.StartedUtc = DateTime.UtcNow;
                status.BytesVerified = 0;
            }
            long start = Stopwatch.GetTimestamp();
            try
            {
                ShardId? position = null;
                while (true)
                {
                    List<ShardRecord> records = _Inventory.After(position, 256, volume, null);
                    if (records.Count == 0) break;
                    // It goes on at the next interval, when the disk is back.
                    if (!CheckPresence(volume)) return;
                    foreach (ShardRecord record in records)
                    {
                        await VerifyOneAsync(record.Id, async bytes =>
                        {
                            long verified;
                            lock (status) verified = status.BytesVerified += bytes;
                            StorageNodeTelemetry.BytesScrubbed.Add(bytes);
                            double ahead = (double)verified / _Settings.Scrub.BytesPerSecond - Stopwatch.GetElapsedTime(start).TotalSeconds;
                            if (ahead > 0.01) await Task.Delay(TimeSpan.FromSeconds(Math.Min(ahead, 60)), token).ConfigureAwait(false);
                        }, token).ConfigureAwait(false);
                        position = record.Id;
                    }
                }
                DateTime now = DateTime.UtcNow;
                VolumeLabel label = volume.Label;
                volume.SaveLabel(new VolumeLabel { StorageNodeId = label.StorageNodeId, VolumeId = label.VolumeId, Volumes = label.Volumes, CreatedUtc = label.CreatedUtc, LastScrubUtc = now });
                lock (status) status.CompletedUtc = now;
            }
            finally
            {
                lock (status) status.StartedUtc = null;
            }
        }

        private async Task<ShardVerifyResult> VerifyOneAsync(ShardId id, Func<long, Task>? progress, CancellationToken token)
        {
            ShardVerifyResult result = new ShardVerifyResult { ExtentId = id.ExtentId, ShardIndex = id.Index, Generation = id.Generation };
            int chunk = 0;
            try
            {
                int chunks;
                int chunkBytes;
                string expected;
                long body;
                using (ShardContent content = OpenRead(id, 0, 0))
                {
                    chunkBytes = content.Description.Head.ChunkBytes;
                    body = content.Description.BodyBytes;
                    chunks = (int)ShardFile.ChunksOf(body, chunkBytes);
                    expected = content.Description.BodySha256;
                }
                if (progress != null) await progress(ShardTail.Length + chunks * 4L).ConfigureAwait(false);
                byte[] buffer = ArrayPool<byte>.Shared.Rent((int)Math.Min(chunkBytes, Math.Max(1, body)));
                try
                {
                    using (IncrementalHash sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                    {
                        while (chunk < chunks)
                        {
                            try
                            {
                                using (ShardContent content = OpenRead(id, (long)chunk * chunkBytes, -1))
                                {
                                    while (chunk < chunks)
                                    {
                                        int length = (int)Math.Min(chunkBytes, body - (long)chunk * chunkBytes);
                                        await content.Body.ReadExactlyAsync(buffer.AsMemory(0, length), token).ConfigureAwait(false);
                                        sha.AppendData(buffer, 0, length);
                                        chunk++;
                                        if (progress != null) await progress(length).ConfigureAwait(false);
                                    }
                                }
                            }
                            catch (StorageNodeException e) when (e.Error == StorageNodeErrorEnum.ShardCorrupt)
                            {
                                result.Outcome = e.InnerException is IOException ? ShardVerifyOutcomeEnum.Unreadable : ShardVerifyOutcomeEnum.Corrupt;
                                result.Error ??= e.Message;
                                result.BadChunks.Add(chunk);
                                if (result.BadChunks.Count >= _MaxBadChunks) return result;
                                // The rest is read too, to say how much is damaged.
                                chunk++;
                            }
                        }
                        if (result.Outcome != ShardVerifyOutcomeEnum.Valid) return result;
                        result.BodySha256 = Convert.ToHexStringLower(sha.GetHashAndReset());
                        if (result.BodySha256 == expected) return result;
                        result.Outcome = ShardVerifyOutcomeEnum.Corrupt;
                        result.Error = "The body does not match its SHA-256.";
                        Report(id, _Inventory.Find(id)?.Volume, FindingKindEnum.Corrupt, result.Error);
                        return result;
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
            }
            catch (StorageNodeException e)
            {
                result.Outcome = e.Error == StorageNodeErrorEnum.NotFound ? ShardVerifyOutcomeEnum.Missing : e.InnerException is IOException ? ShardVerifyOutcomeEnum.Unreadable : ShardVerifyOutcomeEnum.Corrupt;
                result.Error = e.Message;
                return result;
            }
        }

        private void ReportMissing(ShardId id, IShardVolume volume)
        {
            _Inventory.Remove(id);
            Report(id, volume, FindingKindEnum.Missing, "The file is gone.");
        }

        private void Report(ShardId id, IShardVolume? volume, FindingKindEnum kind, string detail)
        {
            lock (_FindingsLock)
            {
                if (_Findings.ContainsKey(id) || _Findings.Count >= _MaxFindings) return;
                _Findings[id] = new ShardFinding
                {
                    Id = GenerateId(StorageNodeConstants.FindingIdPrefix),
                    Kind = kind,
                    ExtentId = id.ExtentId,
                    ShardIndex = id.Index,
                    Generation = id.Generation,
                    VolumeId = volume?.VolumeId ?? String.Empty,
                    Detail = detail,
                    FoundUtc = DateTime.UtcNow
                };
            }
            volume?.CountError(detail, false);
            StorageNodeTelemetry.Findings.Add(1, new KeyValuePair<string, object?>("kind", kind.ToString()));
            _Logging?.Warn(_Header + "shard " + id + " on volume " + (volume?.VolumeId ?? "unknown") + ": " + detail);
        }

        private ScrubStatus ScrubOf(IShardVolume volume, long used)
        {
            ScrubStatus scrub = _Scrubs[volume];
            lock (scrub) return new ScrubStatus { StartedUtc = scrub.StartedUtc, CompletedUtc = scrub.CompletedUtc, BytesVerified = scrub.BytesVerified, BytesTotal = used };
        }
    }
}
