namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Jobs;
    using PepperX.Core.Jobs.Handlers;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage;
    using PepperX.Core.Storage.Manifest;
    using PepperX.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// Writes queued object manifest records to the storage nodes (FILE_PROTOCOLS_PLAN.md FP1.5): every controller runs one;
    /// records are taken with <c>SKIP LOCKED</c>, so writers never write the same record twice at once. A pass runs every
    /// <c>Storage.StructuredSnapshotDelaySeconds</c> (at least <see cref="FilesSettings.ManifestMinimumIntervalSeconds"/>),
    /// so that bounds how far a rebuild can fall behind. After <c>Files.ManifestCheckpointEvery</c> segments a container
    /// gets a checkpoint and its earlier segments are retired. Thread safe.
    /// </summary>
    public sealed class ManifestWriterService : IDisposable
    {
        #region Private-Members

        private readonly string _Header = "[ManifestWriterService] ";
        private readonly IManifestMethods _Manifests;
        private readonly IExtentStorageDriver _Storage;
        private readonly PepperXSettings _Settings;
        private readonly LoggingModule? _Logging;
        private readonly ExtentReclaimer? _Reclaimer;
        private readonly SemaphoreSlim _Pass = new SemaphoreSlim(1, 1);
        private bool _Disposed;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a writer.
        /// </summary>
        /// <param name="manifests">The database's manifest methods.</param>
        /// <param name="storage">Extent storage.</param>
        /// <param name="settings">Settings.</param>
        /// <param name="logging">Logging, or null.</param>
        /// <param name="reclaimer">Marks the files that written records replace, or null.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public ManifestWriterService(IManifestMethods manifests, IExtentStorageDriver storage, PepperXSettings settings, LoggingModule? logging = null, ExtentReclaimer? reclaimer = null)
        {
            _Manifests = manifests ?? throw new ArgumentNullException(nameof(manifests));
            _Storage = storage ?? throw new ArgumentNullException(nameof(storage));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Logging = logging;
            _Reclaimer = reclaimer;
        }

        /// <summary>
        /// A writer for a database that keeps manifests, or null.
        /// </summary>
        /// <param name="db">Database.</param>
        /// <param name="storage">Storage.</param>
        /// <param name="settings">Settings.</param>
        /// <param name="logging">Logging, or null.</param>
        /// <returns>Writer, or null in Memory mode.</returns>
        public static ManifestWriterService? For(IMetadataDatabaseDriver db, IExtentStorageDriver storage, PepperXSettings settings, LoggingModule? logging = null)
        {
            if (db == null) throw new ArgumentNullException(nameof(db));
            return db.Manifests == null ? null : new ManifestWriterService(db.Manifests, storage, settings, logging, new ExtentReclaimer(db, storage, logging));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Register the recurring pass with a job host: a schedule enqueues one job for the cluster every
        /// <c>Storage.StructuredSnapshotDelaySeconds</c>, and it goes on until the queue is empty.
        /// </summary>
        /// <param name="jobs">Job host.</param>
        /// <exception cref="ArgumentNullException"><paramref name="jobs"/> is null.</exception>
        public void RegisterJobs(JobHostService jobs)
        {
            ArgumentNullException.ThrowIfNull(jobs);
            jobs.RegisterOnce(new PassJobHandler(JobKinds.ManifestPass, "manifest-pass", "Writes queued manifest records to storage.", "records",
                settings => Math.Max(FilesSettings.ManifestMinimumIntervalSeconds, settings.Storage.StructuredSnapshotDelaySeconds), _ => true, async (context, token) =>
                {
                    while (true)
                    {
                        int written = await RunOnceAsync(token).ConfigureAwait(false);
                        if (written == 0) return JobStepResult.Done(0);
                        await context.ReportAsync(written, null, 0, token).ConfigureAwait(false);
                        await context.CheckpointAsync("manifest-batch").ConfigureAwait(false);
                    }
                }));
        }

        /// <summary>
        /// One pass: drain every container that has records waiting.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Records written.</returns>
        public async Task<int> RunOnceAsync(CancellationToken token = default)
        {
            int written = 0;
            await _Pass.WaitAsync(token).ConfigureAwait(false);
            try
            {
                List<string> containers = await _Manifests.ListQueuedContainersAsync(FilesSettings.ManifestContainersPerPass, token).ConfigureAwait(false);
                foreach (string containerId in containers) written += await DrainContainerAsync(containerId, token).ConfigureAwait(false);
            }
            finally
            {
                _Pass.Release();
            }
            return written;
        }

        /// <summary>
        /// Write a container's waiting records now (a commit that asked to wait for its record).
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task FlushContainerAsync(string containerId, CancellationToken token)
        {
            await DrainContainerAsync(containerId, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Write a container's queued records now and return once no record of the object is left queued (F21). A record
        /// another controller has taken is on its way to a segment; this waits for it rather than returning early, up to
        /// <c>Storage.Distributed.WriteTimeoutMs</c>.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="objectId">Object ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <exception cref="TimeoutException">A record of the object is still queued after the timeout.</exception>
        public async Task FlushObjectAsync(string containerId, long objectId, CancellationToken token)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(_Settings.Storage.Distributed.WriteTimeoutMs);
            while (true)
            {
                await DrainContainerAsync(containerId, token).ConfigureAwait(false);
                if ((await _Manifests.ReadQueuedAsync(objectId, token).ConfigureAwait(false)).Count == 0) return;
                if (DateTime.UtcNow >= deadline)
                    throw new TimeoutException("A manifest record of object " + objectId + " is still queued after " + _Settings.Storage.Distributed.WriteTimeoutMs + " ms.");
                await Task.Delay(FilesSettings.ManifestFlushPollMs, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Write a checkpoint of a container now and retire its earlier segments.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Segments retired, or -1 when another writer holds the checkpoint.</returns>
        public async Task<int> CheckpointAsync(string containerId, CancellationToken token)
        {
            List<long>? retired = await _Manifests.CheckpointAsync(containerId, WriteAsync, token).ConfigureAwait(false);
            if (retired == null) return -1;
            foreach (long segment in retired)
            {
                try
                {
                    await _Storage.DeleteObjectManifestAsync(containerId, segment, token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // A retired segment left in storage only repeats what the checkpoint says.
                    _Logging?.Debug(_Header + "could not delete manifest segment " + segment + " of " + containerId + ": " + ex.Message);
                }
            }
            return retired.Count;
        }

        /// <summary>
        /// Stop the passes.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            _Pass.Dispose();
        }

        #endregion

        #region Private-Methods

        private async Task<int> DrainContainerAsync(string containerId, CancellationToken token)
        {
            int written = 0;
            HashSet<string> named = new HashSet<string>(StringComparer.Ordinal);
            while (true)
            {
                int n = await _Manifests.DrainAsync(containerId, FilesSettings.ManifestSegmentRecords, async (segment, ct) =>
                {
                    await WriteAsync(segment, ct).ConfigureAwait(false);
                    foreach (ManifestRecord record in segment.Records)
                    {
                        if (record.Pieces == null) continue;
                        foreach (ManifestPiece piece in record.Pieces) named.Add(piece.ExtentId);
                    }
                }, token).ConfigureAwait(false);
                written += n;
                if (n < FilesSettings.ManifestSegmentRecords) break;
            }
            // The record now says what the object is, so the header of the file under a piece list no longer has to.
            if (_Reclaimer != null) await _Reclaimer.MarkReplacedAsync(named, token).ConfigureAwait(false);
            if (written > 0 && await _Manifests.SegmentsSinceCheckpointAsync(containerId, token).ConfigureAwait(false) >= _Settings.Files.ManifestCheckpointEvery)
            {
                await CheckpointAsync(containerId, token).ConfigureAwait(false);
            }
            return written;
        }

        private async Task WriteAsync(ManifestSegment segment, CancellationToken token)
        {
            if (!await _Storage.WriteObjectManifestAsync(segment, token).ConfigureAwait(false))
                throw new InvalidOperationException("The storage driver keeps no object manifests.");
            FileDataTelemetry.RecordManifestRecords(segment.Records.Count);
        }

        #endregion
    }
}
