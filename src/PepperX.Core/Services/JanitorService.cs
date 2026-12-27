namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Jobs;
    using PepperX.Core.Jobs.Handlers;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage;
    using PepperX.Core.Storage.Format;
    using PepperX.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// Periodic maintenance: finishes orphaned tombstoned extents (for structured values this purges their
    /// member rows by cascade and their snapshot files), reclaims intent rows of writes that never committed and
    /// retained extents no backup references any more (D37), runs backup retention, purges expired leases and
    /// leases held by dead nodes, removes stale temp files, prunes request history, and reports extent files no
    /// row names. Those files are never deleted: a missing row does not prove a file is garbage.
    /// </summary>
    public sealed class JanitorService : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// How old an extent file with no <c>extents</c> row must be before it is reported as unreferenced.
        /// Default one hour. Such files are reported (log and the <c>pepperx.storage.unreferenced_*</c> gauges),
        /// never deleted (D37).
        /// </summary>
        public TimeSpan OrphanMinimumAge
        {
            get
            {
                return _OrphanMinimumAge;
            }
            set
            {
                if (value < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(OrphanMinimumAge));
                _OrphanMinimumAge = value;
            }
        }

        /// <summary>
        /// How often the unreferenced-file pass runs (it reads every extent location). Default one hour.
        /// </summary>
        public TimeSpan OrphanInterval
        {
            get
            {
                return _OrphanInterval;
            }
            set
            {
                if (value <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(OrphanInterval));
                _OrphanInterval = value;
            }
        }

        /// <summary>
        /// Backup maintenance run on every pass (retention and stale backups), set by the host when backups are
        /// available; null to skip.
        /// </summary>
        public Func<CancellationToken, Task>? BackupMaintenance { get; set; } = null;

        /// <summary>
        /// Snapshot maintenance run on every pass (schedules, expiry, stale captures and clones), set by the host when
        /// snapshots are available; null to skip. It runs before retained extents are released, so what it frees goes in the
        /// same pass.
        /// </summary>
        public Func<CancellationToken, Task>? SnapshotMaintenance { get; set; } = null;

        /// <summary>
        /// Analytics maintenance run on every pass beside the request history prune (per-tier retention and slow
        /// request pruning, M25-04), set by the host when analytics is wired; null to skip.
        /// </summary>
        public Func<CancellationToken, Task>? AnalyticsMaintenance { get; set; } = null;

        /// <summary>
        /// File protocol state maintenance run on every pass (archive/FILE_PROTOCOLS_PLAN.md FP5): failed NFS instances to a grace
        /// period, grace periods that are over, expired NFS clients, lapsed SMB instances, stale break requests. Returns the
        /// number of items it handled. Set by the host; null to skip.
        /// </summary>
        public Func<CancellationToken, Task<int>>? FileStateMaintenance { get; set; } = null;

        /// <summary>
        /// Refreshes further gauges that this controller reports, or null.
        /// </summary>
        public Func<CancellationToken, Task>? GaugeRefresh { get; set; } = null;

        /// <summary>
        /// Multipart uploads purged as expired since start (the analytics <c>MultipartExpired</c> gauge reads deltas).
        /// </summary>
        public long ExpiredMultipartUploads
        {
            get
            {
                return Interlocked.Read(ref _ExpiredMultipartUploads);
            }
        }

        /// <summary>
        /// Locations listed in an unreferenced-file report at most. Clamped to the range 0 to 100,000. Default 100.
        /// </summary>
        public int MaxReportedLocations
        {
            get
            {
                return _MaxReportedLocations;
            }
            set
            {
                _MaxReportedLocations = Math.Clamp(value, 0, 100000);
            }
        }

        #endregion

        #region Private-Members

        private readonly string _Header = "[JanitorService] ";
        private readonly IMetadataDatabaseDriver _Db;
        private readonly IExtentStorageDriver _Storage;
        private readonly ObjectDeleteService _DeleteService;
        private readonly ClusterSettings _Cluster;
        private readonly RequestHistorySettings _RequestHistory;
        private readonly S3Settings _S3;
        private readonly LoggingModule? _Logging;
        private Timer? _Timer;
        private int _Running;
        private bool _Disposed;
        private TimeSpan _OrphanMinimumAge = TimeSpan.FromHours(1);
        private TimeSpan _OrphanInterval = TimeSpan.FromHours(1);
        private long _ExpiredMultipartUploads = 0;
        private int _MaxReportedLocations = 100;
        private readonly StorageSettings _StorageSettings;
        private const int _ReclaimBatchSize = 500;
        private DateTime _LastOrphanPassUtc = DateTime.MinValue;
        private const int _OrphanBatchSize = 500;
        private LivenessHandle? _Live = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the janitor.
        /// </summary>
        /// <param name="db">Metadata database driver.</param>
        /// <param name="storage">Extent storage driver.</param>
        /// <param name="deleteService">Delete service used to finish tombstoned extents.</param>
        /// <param name="settings">Application settings.</param>
        /// <param name="logging">Optional logging module.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public JanitorService(IMetadataDatabaseDriver db, IExtentStorageDriver storage, ObjectDeleteService deleteService, PepperXSettings settings, LoggingModule? logging = null)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _Storage = storage ?? throw new ArgumentNullException(nameof(storage));
            _DeleteService = deleteService ?? throw new ArgumentNullException(nameof(deleteService));
            _Cluster = settings.Cluster;
            _RequestHistory = settings.RequestHistory;
            _S3 = settings.S3;
            _StorageSettings = settings.Storage;
            _Logging = logging;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Register the maintenance passes with a job host: each is a schedule that enqueues one job for the cluster
        /// (archive/FILE_PROTOCOLS_PLAN.md FP27.4). Set the hooks before the host starts.
        /// </summary>
        /// <param name="jobs">Job host.</param>
        /// <exception cref="ArgumentNullException"><paramref name="jobs"/> is null.</exception>
        public void RegisterJobs(JobHostService jobs)
        {
            ArgumentNullException.ThrowIfNull(jobs);
            Func<PepperXSettings, int> interval = settings => settings.Cluster.JanitorIntervalSeconds;
            Func<PepperXSettings, bool> durable = _ => _Db.Backups != null;
            jobs.RegisterOnce(new PassJobHandler(JobKinds.ClusterCleanup, "cluster-cleanup", "Clears what stopped controllers leave: read leases, their own records, and file protocol state.", "records", interval, _ => true, CleanUpClusterAsync));
            jobs.RegisterOnce(new PassJobHandler(JobKinds.HistoryPrune, "history-prune", "Deletes request history past RequestHistory.RetentionDays.", "records", interval, _ => true, PruneHistoryAsync));
            jobs.RegisterOnce(new PassJobHandler(JobKinds.MultipartExpiry, "multipart-expiry", "Deletes multipart uploads that nobody completed, and staged parts without an upload.", "uploads", interval, _ => true, PurgeExpiredMultipartUploadsAsync));
            jobs.RegisterOnce(new PassJobHandler(JobKinds.ExtentCleanup, "extent-cleanup", "Destroys the content of writes that never committed, and retained content that nothing refers to any more.", "extents", interval, durable,
                async token => _Db.Backups == null ? 0 : await ReclaimPendingAsync(token).ConfigureAwait(false) + (long)await ReclaimRetainedAsync(token).ConfigureAwait(false)));
            jobs.RegisterOnce(new PassJobHandler(JobKinds.UnreferencedFiles, "unreferenced-files", "Counts extent files without a database row. Deletes nothing.", "files", _ => (int)_OrphanInterval.TotalSeconds, durable, async (context, token) =>
            {
                UnreferencedFilesReport report = await ReportUnreferencedFilesAsync(token).ConfigureAwait(false);
                JobStepResult done = JobStepResult.Done(report.Files);
                done.Payload = new JsonObject { ["Files"] = (long)report.Files, ["Bytes"] = report.Bytes };
                return done;
            }));
            jobs.RegisterOnce(new PassJobHandler(JobKinds.BackupRetention, "backup-retention", "Deletes expired backups, and marks backups of an earlier version that stopped as Failed.", "backups", interval, _ => BackupMaintenance != null, token => BackupMaintenance == null ? Task.FromResult(0L) : CountAsync(BackupMaintenance(token))));
            jobs.RegisterOnce(new PassJobHandler(JobKinds.SnapshotMaintenance, "snapshot-maintenance", "Starts due snapshot schedules, deletes expired snapshots, and measures what snapshots alone keep.", "snapshots", interval, _ => SnapshotMaintenance != null, token => SnapshotMaintenance == null ? Task.FromResult(0L) : CountAsync(SnapshotMaintenance(token))));
            jobs.RegisterOnce(new PassJobHandler(JobKinds.AnalyticsRetention, "analytics-retention", "Deletes analytics data past its retention.", "records", interval, _ => AnalyticsMaintenance != null, token => AnalyticsMaintenance == null ? Task.FromResult(0L) : CountAsync(AnalyticsMaintenance(token))));
        }

        /// <summary>
        /// Start this controller's own upkeep, every <c>Cluster.JanitorIntervalSeconds</c>: writes it gave up on, and the gauges it
        /// reports. The work for the cluster is in the jobs of <see cref="RegisterJobs"/>.
        /// </summary>
        /// <param name="liveness">Registry that shows the loop, or null.</param>
        public void Start(LivenessRegistry? liveness = null)
        {
            int intervalMs = _Cluster.JanitorIntervalSeconds * 1000;
            _Live = liveness?.Register("janitor.node", "Clears abandoned writes of this controller and refreshes the gauges it reports.", TimeSpan.FromMilliseconds(intervalMs));
            _Timer = new Timer(_ => Tick(), null, intervalMs, intervalMs);
        }

        /// <summary>
        /// Run this controller's own upkeep once.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task RunUpkeepAsync(CancellationToken token = default)
        {
            long started = Stopwatch.GetTimestamp();
            bool succeeded = false;
            try
            {
                PepperXTelemetry.AddJanitorItems("temp_files", await _Storage.CleanupTempFilesAsync(TimeSpan.FromHours(1), token).ConfigureAwait(false));
                await RefreshGaugesAsync(token).ConfigureAwait(false);
                succeeded = true;
            }
            finally
            {
                PepperXTelemetry.RecordJanitorRun(Stopwatch.GetElapsedTime(started).TotalSeconds, succeeded);
            }
        }

        /// <summary>
        /// Run every maintenance pass now, on this controller and without a job each. The schedules do the same one by one.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task RunOnceAsync(CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("janitor.run", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                await _DeleteService.FinishLeftAsync(token).ConfigureAwait(false);
                await CleanUpClusterAsync(token).ConfigureAwait(false);
                PepperXTelemetry.AddJanitorItems("temp_files", await _Storage.CleanupTempFilesAsync(TimeSpan.FromHours(1), token).ConfigureAwait(false));
                await PruneHistoryAsync(token).ConfigureAwait(false);

                if (AnalyticsMaintenance != null)
                {
                    try
                    {
                        await AnalyticsMaintenance(token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _Logging?.Warn(_Header + "analytics maintenance failed: " + ex.Message);
                    }
                }

                try
                {
                    await PurgeExpiredMultipartUploadsAsync(token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _Logging?.Warn(_Header + "multipart upload purge failed: " + ex.Message);
                }

                if (_Db.Backups != null)
                {
                    try
                    {
                        await ReclaimReferencesAsync(token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _Logging?.Warn(_Header + "extent reference pass failed: " + ex.Message);
                    }
                }
                else if (SnapshotMaintenance != null)
                {
                    // Memory mode has no extent reference pass, which runs snapshot maintenance in Durable mode.
                    try
                    {
                        await SnapshotMaintenance(token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _Logging?.Warn(_Header + "snapshot maintenance failed: " + ex.Message);
                    }
                }

                if (DateTime.UtcNow - _LastOrphanPassUtc >= _OrphanInterval)
                {
                    _LastOrphanPassUtc = DateTime.UtcNow;
                    try
                    {
                        await ReportUnreferencedFilesAsync(token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _Logging?.Warn(_Header + "unreferenced file pass failed: " + ex.Message);
                    }
                }
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordJanitorRun(Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Reclaim what extent references leave behind (D37): intent rows of writes that never committed (older than
        /// <c>Storage.PendingExtentTimeoutSeconds</c>; a committed write consumed its intent, so it is never
        /// touched), and retained extents whose last reference went away. Then run backup maintenance and publish
        /// the reference gauges. Every destroy goes through the reclaimer, under the extent's row lock.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Extents destroyed.</returns>
        public async Task<int> ReclaimReferencesAsync(CancellationToken token = default)
        {
            if (_Db.Backups == null) return 0;
            int destroyed = 0;

            destroyed += await ReclaimPendingAsync(token).ConfigureAwait(false);

            if (BackupMaintenance != null)
            {
                try
                {
                    await BackupMaintenance(token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _Logging?.Warn(_Header + "backup maintenance failed: " + ex.Message);
                }
            }

            if (SnapshotMaintenance != null)
            {
                try
                {
                    await SnapshotMaintenance(token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _Logging?.Warn(_Header + "snapshot maintenance failed: " + ex.Message);
                }
            }

            destroyed += await ReclaimRetainedAsync(token).ConfigureAwait(false);

            BackupTelemetry.SetSummary(await _Db.Backups.ReadSummaryAsync(token).ConfigureAwait(false));
            return destroyed;
        }

        /// <summary>
        /// Report extent files that have no <c>extents</c> row and are older than <see cref="OrphanMinimumAge"/>
        /// (D37). They are logged at Warn and counted in the <c>pepperx.storage.unreferenced_files</c> and
        /// <c>pepperx.storage.unreferenced_bytes</c> gauges, and never deleted: the database may be an older copy
        /// that does not know them. <c>rehydrate --mode Verify</c> lists them; <c>rehydrate</c> adopts them.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The report.</returns>
        public async Task<UnreferencedFilesReport> ReportUnreferencedFilesAsync(CancellationToken token = default)
        {
            UnreferencedFilesReport report = new UnreferencedFilesReport();
            Dictionary<string, string> batch = new Dictionary<string, string>(StringComparer.Ordinal);

            await foreach (string location in _Storage.EnumerateExtentLocationsAsync(token).ConfigureAwait(false))
            {
                string id = _Storage.ExtentIdOf(location);
                if (id.Length == 0) continue;
                batch[id] = location;
                if (batch.Count >= _OrphanBatchSize)
                {
                    await ReportBatchAsync(batch, report, token).ConfigureAwait(false);
                    batch.Clear();
                }
            }
            if (batch.Count > 0) await ReportBatchAsync(batch, report, token).ConfigureAwait(false);

            BackupTelemetry.SetUnreferenced(report.Files, report.Bytes);
            if (report.Files > 0)
            {
                _Logging?.Warn(_Header + report.Files + " extent file(s) (" + report.Bytes + " bytes) have no database row; they are kept. Run rehydrate --mode Verify to list them, or rehydrate to adopt them.");
            }
            return report;
        }

        /// <summary>
        /// Stop the janitor timer.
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

        private void Tick()
        {
            if (Interlocked.CompareExchange(ref _Running, 1, 0) != 0) return;

            _ = Task.Run(async () =>
            {
                try
                {
                    await RunUpkeepAsync(CancellationToken.None).ConfigureAwait(false);
                    _Live?.Tick();
                }
                catch (Exception ex)
                {
                    _Live?.Fail(ex.Message);
                    _Logging?.Warn(_Header + "maintenance pass failed: " + ex.Message);
                }
                finally
                {
                    Interlocked.Exchange(ref _Running, 0);
                }
            });
        }

        private async Task<long> PurgeExpiredMultipartUploadsAsync(CancellationToken token)
        {
            // Purge expired upload rows and reclaim their staged blobs.
            IReadOnlyList<string> expired = await _Db.MultipartUploads.PurgeExpiredAsync(DateTime.UtcNow, token).ConfigureAwait(false);
            Interlocked.Add(ref _ExpiredMultipartUploads, expired.Count);
            foreach (string uploadId in expired)
            {
                try
                {
                    await _Storage.DeletePartsAsync(uploadId, token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _Logging?.Debug(_Header + "could not delete staged parts for expired upload " + uploadId + ": " + ex.Message);
                }
            }

            // Reclaim staging directories whose upload row is gone (crash recovery), preserving any that
            // still have a live upload and any younger than the expiry window.
            IReadOnlyList<string> known = await _Db.MultipartUploads.ListActiveUploadIdsAsync(token).ConfigureAwait(false);
            int orphaned = await _Storage.CleanupOrphanedPartsAsync(TimeSpan.FromDays(_S3.MultipartUploadExpiryDays), known, token).ConfigureAwait(false);
            return expired.Count + orphaned;
        }

        private async Task<long> CleanUpClusterAsync(CancellationToken token)
        {
            long handled = await _Db.ReadLeases.PurgeExpiredAsync(token).ConfigureAwait(false);
            PepperXTelemetry.AddJanitorItems("leases", handled);
            handled += await PurgeDeadNodesAsync(token).ConfigureAwait(false);
            if (FileStateMaintenance == null) return handled;
            try
            {
                int state = await FileStateMaintenance(token).ConfigureAwait(false);
                PepperXTelemetry.AddJanitorItems("fs_state", state);
                handled += state;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _Logging?.Warn(_Header + "file protocol state maintenance failed: " + ex.Message);
            }
            return handled;
        }

        private async Task<long> PruneHistoryAsync(CancellationToken token)
        {
            int pruned = await _Db.RequestHistory.PruneAsync(DateTime.UtcNow.AddDays(-_RequestHistory.RetentionDays), token).ConfigureAwait(false);
            PepperXTelemetry.AddJanitorItems("request_history", pruned);
            return pruned;
        }

        // Intent rows of writes that never committed.
        private async Task<int> ReclaimPendingAsync(CancellationToken token)
        {
            IReadOnlyList<Extent> stale = await _Db.Backups!.ListStalePendingAsync(TimeSpan.FromSeconds(_StorageSettings.PendingExtentTimeoutSeconds), _ReclaimBatchSize, token).ConfigureAwait(false);
            int pending = await _DeleteService.Reclaimer.ReclaimManyAsync(stale, token).ConfigureAwait(false);
            if (pending > 0) _Logging?.Info(_Header + "reclaimed " + pending + " abandoned write intent(s)");
            PepperXTelemetry.AddJanitorItems("pending_extents", pending);
            return pending;
        }

        // Retained extents whose last reference went away.
        private async Task<int> ReclaimRetainedAsync(CancellationToken token)
        {
            IReadOnlyList<Extent> released = await _Db.Backups!.ReleaseUnreferencedRetainedAsync(_ReclaimBatchSize, token).ConfigureAwait(false);
            int retained = await _DeleteService.Reclaimer.ReclaimManyAsync(released, token).ConfigureAwait(false);
            PepperXTelemetry.AddJanitorItems("retained_extents", retained);
            return retained;
        }

        private async Task RefreshGaugesAsync(CancellationToken token)
        {
            if (_Db.Backups != null) BackupTelemetry.SetSummary(await _Db.Backups.ReadSummaryAsync(token).ConfigureAwait(false));
            if (GaugeRefresh != null) await GaugeRefresh(token).ConfigureAwait(false);
            Job? counted = _Db.Jobs == null ? null : await _Db.Jobs.ReadLastCompletedAsync(JobKinds.UnreferencedFiles, token).ConfigureAwait(false);
            if (counted?.Payload != null) BackupTelemetry.SetUnreferenced((long?)counted.Payload["Files"] ?? 0, (long?)counted.Payload["Bytes"] ?? 0);
        }

        private static async Task<long> CountAsync(Task maintenance)
        {
            await maintenance.ConfigureAwait(false);
            return maintenance is Task<int> counted ? await counted.ConfigureAwait(false) : 0;
        }

        private async Task ReportBatchAsync(Dictionary<string, string> batch, UnreferencedFilesReport report, CancellationToken token)
        {
            HashSet<string> existing = await _Db.Extents.ReadExistingIdsAsync(batch.Keys, token).ConfigureAwait(false);
            foreach (KeyValuePair<string, string> entry in batch)
            {
                token.ThrowIfCancellationRequested();
                if (existing.Contains(entry.Key)) continue;

                try
                {
                    DateTime? written = await _Storage.GetLastWriteUtcAsync(entry.Value, token).ConfigureAwait(false);
                    if (!written.HasValue || DateTime.UtcNow - written.Value < _OrphanMinimumAge) continue;

                    long size = 0;
                    try
                    {
                        ExtentHeader header = await _Storage.ReadHeaderAsync(entry.Value, token).ConfigureAwait(false);
                        size = header.SizeBytes;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _Logging?.Debug(_Header + "unreadable header in unreferenced file " + entry.Value + ": " + ex.Message);
                    }

                    report.Files++;
                    report.Bytes += size;
                    if (report.Locations.Count < _MaxReportedLocations) report.Locations.Add(entry.Value);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _Logging?.Debug(_Header + "could not check unreferenced candidate " + entry.Value + ": " + ex.Message);
                }
            }
        }

        private async Task<int> PurgeDeadNodesAsync(CancellationToken token)
        {
            IReadOnlyList<NodeRecord> dead = await _Db.Nodes.ListDeadAsync(_Cluster.NodeDeadAfterSeconds, token).ConfigureAwait(false);
            foreach (NodeRecord node in dead)
            {
                await _Db.ReadLeases.PurgeForNodeAsync(node.Id, token).ConfigureAwait(false);
                await _Db.Nodes.DeleteAsync(node.Id, token).ConfigureAwait(false);
            }
            return dead.Count;
        }

        #endregion
    }
}
