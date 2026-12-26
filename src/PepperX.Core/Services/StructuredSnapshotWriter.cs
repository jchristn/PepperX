namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;
    using PepperX.Core.Helpers;
    using PepperX.Core.Jobs;
    using PepperX.Core.Jobs.Handlers;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage;
    using PepperX.Core.Storage.Format;
    using PepperX.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// Writes version 2 extent snapshots of Durable-mode structured values (M8-06). The database rows are the
    /// truth; the snapshot is what rehydration rebuilds from. After a change the engine calls
    /// <see cref="NotifyChangedAsync"/>: with <c>StructuredSnapshotDelaySeconds</c> at 0 the snapshot is written
    /// before the call returns, otherwise the value is marked dirty and written once the delay has passed,
    /// coalescing every change in between. A periodic pickup writes any value whose snapshot is still stale
    /// (another node's dirty set lost in a crash, a version-gated mark that lost a race), so nothing depends on
    /// the dirty set surviving. Only one node writes a given value at a time (a cluster-wide claim), and a
    /// snapshot is recorded only if the value has not changed since it was read.
    /// </summary>
    public sealed class StructuredSnapshotWriter : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// How often stale snapshots are picked up from the database. Default 30 seconds.
        /// </summary>
        public TimeSpan PickupInterval
        {
            get
            {
                return _PickupInterval;
            }
            set
            {
                if (value <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(PickupInterval));
                _PickupInterval = value;
            }
        }

        /// <summary>
        /// How long a stale value must have gone unchanged before the pickup writes it, so values still being
        /// changed are left to the node changing them. Default: the snapshot delay plus 5 seconds.
        /// </summary>
        public TimeSpan PickupGrace
        {
            get
            {
                return _PickupGrace;
            }
            set
            {
                if (value < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(PickupGrace));
                _PickupGrace = value;
            }
        }

        /// <summary>
        /// Most stale values written per pickup pass. Default 100.
        /// </summary>
        public int PickupBatchSize
        {
            get
            {
                return _PickupBatchSize;
            }
            set
            {
                if (value < 1) throw new ArgumentOutOfRangeException(nameof(PickupBatchSize));
                _PickupBatchSize = value;
            }
        }

        /// <summary>
        /// Snapshots written at once by one pass. Default 8; 1 to 64. One at a time, the writer fell behind a
        /// two-node mixed-type load (M21 soak: snapshot lag grew by about a minute per minute).
        /// </summary>
        public int WriteConcurrency
        {
            get
            {
                return _WriteConcurrency;
            }
            set
            {
                _WriteConcurrency = Math.Clamp(value, 1, 64);
            }
        }

        /// <summary>
        /// The delay between a change and its snapshot.
        /// </summary>
        public TimeSpan Delay
        {
            get
            {
                return TimeSpan.FromTicks(Interlocked.Read(ref _DelayTicks));
            }
        }

        /// <summary>
        /// Snapshot lag above which a warning is logged (rate-limited by <see cref="LagWarningInterval"/>). Default
        /// 60 seconds; at least one second.
        /// </summary>
        public TimeSpan LagWarning
        {
            get
            {
                return _LagWarning;
            }
            set
            {
                _LagWarning = value < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : value;
            }
        }

        /// <summary>
        /// Least time between two snapshot-lag warnings. Default 60 seconds; at least one second.
        /// </summary>
        public TimeSpan LagWarningInterval
        {
            get
            {
                return _LagWarningInterval;
            }
            set
            {
                _LagWarningInterval = value < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : value;
            }
        }

        /// <summary>
        /// Values marked dirty and not yet written.
        /// </summary>
        public int PendingCount
        {
            get
            {
                return _Dirty.Count;
            }
        }

        /// <summary>
        /// Snapshots written and recorded since start.
        /// </summary>
        public long SnapshotsWritten
        {
            get
            {
                return Interlocked.Read(ref _Written);
            }
        }

        /// <summary>
        /// Snapshot attempts skipped: another node held the claim, the value was already current, gone, or of
        /// a type without member tables yet.
        /// </summary>
        public long SnapshotsSkipped
        {
            get
            {
                return Interlocked.Read(ref _Skipped);
            }
        }

        /// <summary>
        /// Snapshots written whose record lost a race with a newer change; the value stays stale and is
        /// written again.
        /// </summary>
        public long SnapshotsSuperseded
        {
            get
            {
                return Interlocked.Read(ref _Superseded);
            }
        }

        /// <summary>
        /// Snapshot attempts that failed with an error.
        /// </summary>
        public long SnapshotsFailed
        {
            get
            {
                return Interlocked.Read(ref _Failed);
            }
        }

        /// <summary>
        /// Snapshot lag now: how long the oldest value still marked dirty on this node has waited since it was
        /// first marked. Zero when nothing is pending.
        /// </summary>
        public TimeSpan SnapshotLag
        {
            get
            {
                DateTime oldest = DateTime.MaxValue;
                foreach (KeyValuePair<string, DateTime> entry in _Dirty)
                {
                    if (entry.Value < oldest) oldest = entry.Value;
                }
                if (oldest == DateTime.MaxValue) return TimeSpan.Zero;
                TimeSpan lag = DateTime.UtcNow - oldest;
                return lag < TimeSpan.Zero ? TimeSpan.Zero : lag;
            }
        }

        /// <summary>
        /// Lag of the most recent snapshot written for a dirty value: from its first mark to its record.
        /// </summary>
        public TimeSpan LastSnapshotLag
        {
            get
            {
                return TimeSpan.FromTicks(Interlocked.Read(ref _LastLagTicks));
            }
        }

        /// <summary>
        /// Largest mark-to-record lag of any snapshot written for a dirty value since start.
        /// </summary>
        public TimeSpan MaxSnapshotLag
        {
            get
            {
                return TimeSpan.FromTicks(Interlocked.Read(ref _MaxLagTicks));
            }
        }

        #endregion

        #region Private-Members

        private readonly string _Header = "[StructuredSnapshotWriter] ";
        private readonly IMetadataDatabaseDriver _Db;
        private readonly IStructuredValueMethods _Values;
        private readonly IExtentStorageDriver _Storage;
        private readonly LoggingModule? _Logging;
        private readonly ExtentReclaimer _Reclaimer;
        private long _DelayTicks;
        private TimeSpan _LagWarning = TimeSpan.FromSeconds(60);
        private TimeSpan _LagWarningInterval = TimeSpan.FromSeconds(60);
        private DateTime _LastLagWarningUtc = DateTime.MinValue;
        private readonly ConcurrentDictionary<string, DateTime> _Dirty = new ConcurrentDictionary<string, DateTime>(StringComparer.Ordinal);
        private readonly TimeSpan _TickInterval;
        private TimeSpan _PickupInterval = TimeSpan.FromSeconds(30);
        private TimeSpan _PickupGrace;
        private int _PickupBatchSize = 100;
        private int _WriteConcurrency = 8;
        private LivenessHandle? _Live = null;
        private Timer? _Timer;
        private int _Running;
        private long _Written;
        private long _Skipped;
        private long _Superseded;
        private long _Failed;
        private long _LastLagTicks;
        private long _MaxLagTicks;
        private bool _Disposed;
        private int _LastPassWritten;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the snapshot writer.
        /// </summary>
        /// <param name="db">Metadata database driver; must offer <see cref="IMetadataDatabaseDriver.StructuredValues"/>.</param>
        /// <param name="storage">Extent storage driver.</param>
        /// <param name="settings">Storage settings (the snapshot delay).</param>
        /// <param name="logging">Optional logging module.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        /// <exception cref="ArgumentException">The driver does not store structured values.</exception>
        public StructuredSnapshotWriter(IMetadataDatabaseDriver db, IExtentStorageDriver storage, StorageSettings settings, LoggingModule? logging = null)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _Storage = storage ?? throw new ArgumentNullException(nameof(storage));
            _Values = db.StructuredValues ?? throw new ArgumentException("The metadata database driver does not store structured values.", nameof(db));
            _Logging = logging;
            _Reclaimer = new ExtentReclaimer(db, storage, logging);
            TimeSpan delay = TimeSpan.FromSeconds(settings.StructuredSnapshotDelaySeconds);
            _DelayTicks = delay.Ticks;
            _PickupGrace = delay + TimeSpan.FromSeconds(5);
            _TickInterval = TimeSpan.FromMilliseconds(Math.Clamp(delay.TotalMilliseconds / 4, 250, 1000));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Register the recurring pickup with a job host: values whose controller stopped before it wrote their storage copy. A
        /// schedule enqueues one job for the cluster every <see cref="PickupInterval"/>.
        /// </summary>
        /// <param name="jobs">Job host.</param>
        /// <exception cref="ArgumentNullException"><paramref name="jobs"/> is null.</exception>
        public void RegisterJobs(JobHostService jobs)
        {
            ArgumentNullException.ThrowIfNull(jobs);
            jobs.RegisterOnce(new PassJobHandler(JobKinds.StructuredSnapshotPickup, "structured-snapshot-pickup", "Writes the storage copies of structured values that a stopped controller did not write.", "values",
                _ => (int)Math.Ceiling(_PickupInterval.TotalSeconds), _ => true, async token => (long)await PickupStaleAsync(token).ConfigureAwait(false)));
        }

        /// <summary>
        /// Start the background timer that writes the values this controller changed. They are known only in its memory, so this
        /// stays a loop of its own.
        /// </summary>
        /// <param name="liveness">Registry that shows the loop, or null.</param>
        public void Start(LivenessRegistry? liveness = null)
        {
            if (_Disposed) throw new ObjectDisposedException(nameof(StructuredSnapshotWriter));
            _Live = liveness?.Register("snapshot.writer", "Writes the storage copies of structured values that this controller changed.", _TickInterval);
            _Timer = new Timer(_ => Tick(), null, _TickInterval, _TickInterval);
        }

        /// <summary>
        /// Change the snapshot delay live (<c>Storage.StructuredSnapshotDelaySeconds</c> through the settings API).
        /// Zero makes later changes write their snapshot synchronously.
        /// </summary>
        /// <param name="seconds">Delay in seconds, 0 to 3,600.</param>
        public void SetDelay(int seconds)
        {
            TimeSpan delay = TimeSpan.FromSeconds(Math.Clamp(seconds, 0, 3600));
            Interlocked.Exchange(ref _DelayTicks, delay.Ticks);
            _PickupGrace = delay + TimeSpan.FromSeconds(5);
        }

        /// <summary>
        /// Mark a value dirty; it is written once the snapshot delay has passed since it was first marked.
        /// </summary>
        /// <param name="extentId">Extent id of the changed value.</param>
        public void MarkDirty(string extentId)
        {
            if (String.IsNullOrEmpty(extentId)) throw new ArgumentNullException(nameof(extentId));
            _Dirty.TryAdd(extentId, DateTime.UtcNow);
        }

        /// <summary>
        /// Record that a value changed (call after the change committed). With a zero delay the snapshot is
        /// written before this returns; otherwise the value is marked dirty.
        /// </summary>
        /// <param name="extentId">Extent id of the changed value.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task NotifyChangedAsync(string extentId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(extentId)) throw new ArgumentNullException(nameof(extentId));
            if (Delay > TimeSpan.Zero)
            {
                MarkDirty(extentId);
                return;
            }
            await WriteSnapshotAsync(extentId, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Write one value's snapshot now, if it is stale.
        /// </summary>
        /// <param name="extentId">Extent id.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when a snapshot was written and recorded.</returns>
        public async Task<bool> WriteSnapshotAsync(string extentId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(extentId)) throw new ArgumentNullException(nameof(extentId));

            IAsyncDisposable? claim = await _Values.TryClaimSnapshotAsync(extentId, token).ConfigureAwait(false);
            if (claim == null)
            {
                // Another node is writing it; if that write loses a race the value stays stale for the pickup.
                Interlocked.Increment(ref _Skipped);
                return false;
            }

            try
            {
                StructuredValueSnapshot? snapshot = await _Values.ReadSnapshotAsync(extentId, token).ConfigureAwait(false);
                if (snapshot == null)
                {
                    Interlocked.Increment(ref _Skipped);
                    return false;
                }

                Extent extent = snapshot.Extent;

                // An empty value never gets a snapshot: Redis has no empty keys except streams, so an empty
                // hash, list, set, or sorted set row is one the engine is about to delete.
                if (extent.MemberCount == 0 && extent.ValueType != ValueTypeEnum.Stream)
                {
                    Interlocked.Increment(ref _Skipped);
                    return false;
                }

                if (extent.SnapshotUtc.HasValue && extent.SnapshotUtc.Value >= extent.LastUpdateUtc && !String.IsNullOrEmpty(extent.StorageLocation))
                {
                    Interlocked.Increment(ref _Skipped);
                    return false;
                }

                Container? container = await _Db.Containers.ReadByIdAsync(extent.ContainerId, token).ConfigureAwait(false);
                if (container == null)
                {
                    Interlocked.Increment(ref _Skipped);
                    return false;
                }

                object? metadataObject = null;
                if (extent.HasMetadataObject && !String.IsNullOrEmpty(extent.StorageLocation))
                {
                    try
                    {
                        metadataObject = (await _Storage.For(extent).ReadHeaderAsync(extent.StorageLocation, token).ConfigureAwait(false)).Object;
                    }
                    catch (Exception ex)
                    {
                        _Logging?.Debug(_Header + "could not carry the metadata object of " + extent.Id + ": " + ex.Message);
                    }
                }

                IBackupMethods? backups = _Db.Backups;
                if (backups == null)
                {
                    // A driver without extent references keeps the pre-D37 layout: the snapshot is the live id's file.
                    ExtentHeader header = BuildSnapshotHeader(extent, container.Name, metadataObject, extent.Id, null);
                    byte[] payload = ValueSnapshotCodec.Encode(snapshot.Value);
                    ExtentWriteResult result;
                    using (MemoryStream ms = new MemoryStream(payload, false))
                    {
                        result = await _Storage.WriteAsync(header, ms, token).ConfigureAwait(false);
                    }

                    bool marked = await _Values.MarkSnapshotWrittenAsync(extent.Id, extent.Version, result.Location, token).ConfigureAwait(false);
                    if (marked)
                    {
                        Interlocked.Increment(ref _Written);
                        return true;
                    }
                    Interlocked.Increment(ref _Superseded);
                    return false;
                }

                // D37: one extent per snapshot. The intent row names the new file before it is written; recording
                // it makes it the value's current snapshot and releases the one it supersedes (which a backup may
                // still need, in which case it is retained rather than destroyed).
                BackupSnapshotCapture capture = await WriteSnapshotFileAsync(extent, container.Name, metadataObject, snapshot.Value, token).ConfigureAwait(false);
                // If the record fails the intent row stays, and the janitor reclaims it (and the file) after the
                // pending timeout.
                SnapshotRecordResult recorded = await backups.RecordSnapshotAsync(extent.Id, extent.Version, capture.SnapshotExtentId, capture.Written!, null, token).ConfigureAwait(false);

                await _Reclaimer.ReclaimManyAsync(recorded.Released, token).ConfigureAwait(false);
                await _Reclaimer.MarkForBackupsOnlyAsync(recorded.ForBackupsOnly, token).ConfigureAwait(false);
                if (recorded.Current)
                {
                    Interlocked.Increment(ref _Written);
                    return true;
                }

                // The value changed (it stays stale and is written again) or is gone; the unused snapshot was
                // released with the record and reclaimed above.
                Interlocked.Increment(ref _Superseded);
                return false;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                Interlocked.Increment(ref _Failed);
                throw;
            }
            finally
            {
                await claim.DisposeAsync().ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Write a snapshot file for a structured value as a new extent (D37): record its intent row, then write
        /// the file. The caller records it with <see cref="IBackupMethods.RecordSnapshotAsync"/>. On failure the
        /// file and intent are removed.
        /// </summary>
        /// <param name="live">The live value's row (labels and tags filled in).</param>
        /// <param name="containerName">Container name for the header.</param>
        /// <param name="metadataObject">Freeform metadata object to carry, or null.</param>
        /// <param name="value">The value to encode.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The written snapshot.</returns>
        /// <exception cref="InvalidOperationException">The driver keeps no extent references.</exception>
        public async Task<BackupSnapshotCapture> WriteSnapshotFileAsync(Extent live, string containerName, object? metadataObject, ValueEnvelope value, CancellationToken token = default)
        {
            if (live == null) throw new ArgumentNullException(nameof(live));
            if (value == null) throw new ArgumentNullException(nameof(value));
            if (_Db.Backups == null) throw new InvalidOperationException("The metadata database driver keeps no extent references.");

            string snapshotId = IdGenerator.GenerateExtentId();
            string? location = _Storage.ResolveLocation(live.ContainerId, snapshotId);
            if (location == null) throw new InvalidOperationException("The storage driver cannot name a snapshot's location in advance.");

            Extent intent = new Extent
            {
                Id = snapshotId,
                ContainerId = live.ContainerId,
                Key = live.Key,
                State = ExtentStateEnum.Pending,
                StorageDriver = _Storage.Type,
                StorageLocation = location,
                ValueType = live.ValueType,
                Version = live.Version,
                SourceExtentId = live.Id
            };
            await _Db.Extents.RecordPendingAsync(intent, token).ConfigureAwait(false);

            ExtentHeader header = BuildSnapshotHeader(live, containerName, metadataObject, snapshotId, live.Id);
            byte[] payload = ValueSnapshotCodec.Encode(value);
            ExtentWriteResult result;
            try
            {
                using (MemoryStream ms = new MemoryStream(payload, false))
                {
                    result = await _Storage.WriteAsync(header, ms, token).ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                try
                {
                    await _Db.Extents.AbandonPendingAsync(snapshotId, ct => _Storage.DeleteAsync(location, ct), CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _Logging?.Debug(_Header + "could not clean up snapshot " + snapshotId + ", the janitor will: " + ex.Message);
                }
                throw;
            }

            return new BackupSnapshotCapture
            {
                SnapshotExtentId = snapshotId,
                LiveExtentId = live.Id,
                Version = live.Version,
                Written = result
            };
        }

        /// <summary>
        /// Write every dirty value now, regardless of the delay.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Snapshots written.</returns>
        public async Task<int> FlushAsync(CancellationToken token = default)
        {
            return await WriteDirtyAsync(DateTime.MaxValue, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Write stale values that have gone unchanged for <see cref="PickupGrace"/>, up to
        /// <see cref="PickupBatchSize"/>.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Snapshots written.</returns>
        public async Task<int> PickupStaleAsync(CancellationToken token = default)
        {
            IReadOnlyList<Extent> stale = await _Values.ListStaleSnapshotsAsync(_PickupGrace, _PickupBatchSize, token).ConfigureAwait(false);
            int written = 0;
            foreach (Extent extent in stale)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (await WriteSnapshotAsync(extent.Id, token).ConfigureAwait(false)) written++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _Logging?.Warn(_Header + "snapshot of " + extent.Id + " failed: " + ex.Message);
                }
            }
            return written;
        }

        /// <summary>
        /// Stop the timer and write every dirty value.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task StopAsync(CancellationToken token = default)
        {
            _Timer?.Dispose();
            _Timer = null;
            while (Interlocked.CompareExchange(ref _Running, 1, 0) != 0)
            {
                await Task.Delay(10, token).ConfigureAwait(false);
            }
            try
            {
                await FlushAsync(token).ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Exchange(ref _Running, 0);
            }
        }

        /// <summary>
        /// Stop the timer. Dirty values not yet written are left to the stale pickup.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Timer?.Dispose();
            _Timer = null;
            _Live?.Dispose();
            _Disposed = true;
        }

        #endregion

        #region Private-Methods

        private static ExtentHeader BuildSnapshotHeader(Extent extent, string containerName, object? metadataObject, string extentId, string? sourceExtentId)
        {
            return new ExtentHeader
            {
                ExtentId = extentId,
                SourceExtentId = sourceExtentId,
                ContainerId = extent.ContainerId,
                ContainerName = containerName,
                Key = extent.Key,
                ContentType = extent.ContentType,
                Labels = new List<string>(extent.Labels),
                Tags = new Dictionary<string, string>(extent.Tags),
                Object = metadataObject,
                ExpiresUtc = extent.ExpiresUtc,
                CreatedUtc = extent.CreatedUtc,
                ValueType = extent.ValueType,
                Version = extent.Version,
                MemberCount = extent.MemberCount,
                MemberBytes = extent.MemberBytes,
                EncodingHint = extent.EncodingHint,
                // D10, V25: the version the snapshot holds (null for an unversioned container's value, so its files
                // are unchanged).
                VersionId = String.IsNullOrEmpty(extent.VersionId) || String.Equals(extent.VersionId, Constants.NullVersionId, StringComparison.Ordinal) ? null : extent.VersionId
            };
        }

        private void RecordLag(TimeSpan lag)
        {
            long ticks = Math.Max(0, lag.Ticks);
            Interlocked.Exchange(ref _LastLagTicks, ticks);
            long max = Interlocked.Read(ref _MaxLagTicks);
            while (ticks > max)
            {
                long seen = Interlocked.CompareExchange(ref _MaxLagTicks, ticks, max);
                if (seen == max) break;
                max = seen;
            }
        }

        private void Tick()
        {
            if (Interlocked.CompareExchange(ref _Running, 1, 0) != 0) return;

            _ = Task.Run(async () =>
            {
                try
                {
                    await WriteDirtyAsync(DateTime.UtcNow - Delay, CancellationToken.None).ConfigureAwait(false);
                    WarnIfLagging();
                    _Live?.Tick();
                }
                catch (Exception ex)
                {
                    _Live?.Fail(ex.Message);
                    _Logging?.Warn(_Header + "snapshot pass failed: " + ex.Message);
                }
                finally
                {
                    Interlocked.Exchange(ref _Running, 0);
                }
            });
        }

        private void WarnIfLagging()
        {
            // M15-05: rate-limited, and never names keys or values.
            TimeSpan lag = SnapshotLag;
            if (lag < _LagWarning) return;
            DateTime now = DateTime.UtcNow;
            if (now - _LastLagWarningUtc < _LagWarningInterval) return;
            _LastLagWarningUtc = now;
            _Logging?.Warn(_Header + "snapshot lag " + ((long)lag.TotalSeconds) + " s (" + PendingCount + " structured values waiting; delay " + ((long)Delay.TotalSeconds) + " s); rehydration from extent files would restore them as of their last snapshot");
        }

        private async Task<int> WriteDirtyAsync(DateTime markedAtOrBefore, CancellationToken token)
        {
            DateTime startUtc = DateTime.UtcNow;
            Stopwatch watch = Stopwatch.StartNew();
            try
            {
                return await WriteDirtyCoreAsync(markedAtOrBefore, token).ConfigureAwait(false);
            }
            finally
            {
                watch.Stop();
                DataTypeTelemetry.RecordSnapshotPass(startUtc, watch.Elapsed, _LastPassWritten, PendingCount);
            }
        }

        private async Task<int> WriteDirtyCoreAsync(DateTime markedAtOrBefore, CancellationToken token)
        {
            _LastPassWritten = 0;
            List<KeyValuePair<string, DateTime>> due = new List<KeyValuePair<string, DateTime>>();
            foreach (KeyValuePair<string, DateTime> entry in _Dirty)
            {
                token.ThrowIfCancellationRequested();
                if (entry.Value > markedAtOrBefore) continue;

                // Remove before writing: a change committed during the write marks the value dirty again.
                if (_Dirty.TryRemove(entry)) due.Add(entry);
            }
            if (due.Count == 0) return 0;

            // Distinct values, written several at a time (each claims its own value across nodes).
            ParallelOptions options = new ParallelOptions { MaxDegreeOfParallelism = _WriteConcurrency, CancellationToken = token };
            await Parallel.ForEachAsync(due, options, async (entry, ct) =>
            {
                try
                {
                    if (await WriteSnapshotAsync(entry.Key, ct).ConfigureAwait(false))
                    {
                        Interlocked.Increment(ref _LastPassWritten);
                        RecordLag(DateTime.UtcNow - entry.Value);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _Logging?.Warn(_Header + "snapshot of " + entry.Key + " failed: " + ex.Message);
                }
            }).ConfigureAwait(false);
            return Volatile.Read(ref _LastPassWritten);
        }

        #endregion
    }
}
