namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Postgresql;
    using PepperX.Core.Enums;
    using PepperX.Core.Jobs;
    using PepperX.Core.Jobs.Handlers;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;
    using PepperX.Core.Settings;
    using PepperX.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// Version retention (S3_VERSIONING_PLAN.md V4, D4): on a schedule
    /// (<see cref="StorageSettings.VersionRetentionSweepIntervalSeconds"/>), permanently deletes the noncurrent versions
    /// each container's retention settings no longer keep, and, with
    /// <see cref="Container.ExpiredObjectDeleteMarkerCleanup"/>, delete markers that are the only remaining version of
    /// their key. <see cref="Container.NoncurrentVersionExpirationDays"/> is measured from when a version became
    /// noncurrent; <see cref="Container.NewerNoncurrentVersions"/> keeps the newest N noncurrent versions of a key; with
    /// both set, a version goes only when both rules say so. One controller runs each pass, as a <c>VersionRetention</c> job; the
    /// claims also skip rows another session holds.
    /// </summary>
    public sealed class VersionRetentionService
    {
        #region Public-Members

        /// <summary>
        /// Rows claimed per batch. Clamped to 1 to 10,000. Default 500.
        /// </summary>
        public int BatchSize
        {
            get
            {
                return _BatchSize;
            }
            set
            {
                _BatchSize = Math.Clamp(value, 1, 10000);
            }
        }

        /// <summary>
        /// Batches per container per pass. Clamped to 1 to 100,000. Default 100.
        /// </summary>
        public int MaxBatchesPerContainer
        {
            get
            {
                return _MaxBatchesPerContainer;
            }
            set
            {
                _MaxBatchesPerContainer = Math.Clamp(value, 1, 100000);
            }
        }

        #endregion

        #region Private-Members

        private readonly string _Header = "[VersionRetentionService] ";
        private readonly IMetadataDatabaseDriver _Db;
        private readonly ObjectDeleteService _DeleteService;
        private readonly StorageSettings _Settings;
        private readonly LoggingModule? _Logging;
        private readonly Func<DateTime> _Clock;
        private int _BatchSize = 500;
        private int _MaxBatchesPerContainer = 100;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="db">Metadata database driver.</param>
        /// <param name="deleteService">Delete service (reclaims the files of removed versions).</param>
        /// <param name="settings">Settings.</param>
        /// <param name="logging">Logging module, or null.</param>
        /// <param name="clock">Clock for the expiration-day cutoff, or null for <see cref="DateTime.UtcNow"/>.</param>
        public VersionRetentionService(IMetadataDatabaseDriver db, ObjectDeleteService deleteService, PepperXSettings settings, LoggingModule? logging = null, Func<DateTime>? clock = null)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _DeleteService = deleteService ?? throw new ArgumentNullException(nameof(deleteService));
            _Settings = settings.Storage;
            _Logging = logging;
            _Clock = clock ?? (() => DateTime.UtcNow);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Run one retention pass over every container that has noncurrent versions or delete markers.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Versions and markers removed.</returns>
        public async Task<long> RunOnceAsync(CancellationToken token = default)
        {
            return await PassAsync(null, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Register the recurring pass with a job host: a schedule enqueues one job for the cluster every
        /// <see cref="StorageSettings.VersionRetentionSweepIntervalSeconds"/>.
        /// </summary>
        /// <param name="jobs">Job host.</param>
        /// <exception cref="ArgumentNullException"><paramref name="jobs"/> is null.</exception>
        public void RegisterJobs(JobHostService jobs)
        {
            ArgumentNullException.ThrowIfNull(jobs);
            jobs.RegisterOnce(new PassJobHandler(JobKinds.VersionRetention, "version-retention", "Deletes the object versions and delete markers that containers' retention settings no longer keep.", "versions",
                settings => settings.Storage.VersionRetentionSweepIntervalSeconds, _ => true, async (context, token) =>
                {
                    await PassAsync(async removed =>
                    {
                        await context.ReportAsync(removed, null, 0, token).ConfigureAwait(false);
                        await context.CheckpointAsync("retention-container").ConfigureAwait(false);
                    }, token).ConfigureAwait(false);
                    return JobStepResult.Done(0);
                }));
        }

        /// <summary>
        /// Apply one container's retention settings now, without a job (the claims skip rows another session
        /// holds, so this is safe alongside a running pass).
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Versions and markers removed.</returns>
        public async Task<long> RunContainerAsync(string containerId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            Container? container = await _Db.Containers.ReadByIdAsync(containerId, token).ConfigureAwait(false);
            if (container == null) return 0;
            return await ApplyAsync(container, _Clock(), token).ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        private async Task<long> PassAsync(Func<long, Task>? progress, CancellationToken token)
        {
            DateTime now = _Clock();
            long removed = 0;
            int containers = 0;
            IReadOnlyList<ContainerStatistics> all = await _Db.Containers.ReadAllStatisticsAsync(token).ConfigureAwait(false);
            foreach (ContainerStatistics stats in all)
            {
                token.ThrowIfCancellationRequested();
                if (stats.NoncurrentVersionCount <= 0 && stats.DeleteMarkerCount <= 0) continue;
                Container? container = await _Db.Containers.ReadByIdAsync(stats.Id, token).ConfigureAwait(false);
                if (container == null) continue;
                containers++;

                try
                {
                    long here = await ApplyAsync(container, now, token).ConfigureAwait(false);
                    removed += here;
                    if (progress != null && here > 0) await progress(here).ConfigureAwait(false);
                }
                catch (Exception ex) when (!(ex is OperationCanceledException))
                {
                    _Logging?.Warn(_Header + "retention of container " + container.Id + " deferred: " + ex.Message);
                }
            }

            _Logging?.Debug(_Header + "pass over " + containers + " container(s) with versions: removed " + removed + " noncurrent version(s) and delete marker(s)");
            return removed;
        }

        private async Task<long> ApplyAsync(Container container, DateTime now, CancellationToken token)
        {
            ContainerRetentionSettings retention = container.GetRetentionSettings();
            long removed = 0;
            if (retention.NoncurrentVersionExpirationDays.HasValue || retention.NewerNoncurrentVersions.HasValue)
                removed += await ExpireVersionsAsync(container, retention, now, token).ConfigureAwait(false);
            if (retention.ExpiredObjectDeleteMarkerCleanup)
                removed += await CleanMarkersAsync(container, token).ConfigureAwait(false);
            return removed;
        }

        private async Task<long> ExpireVersionsAsync(Container container, ContainerRetentionSettings retention, DateTime now, CancellationToken token)
        {
            long removed = 0;
            for (int batch = 0; batch < _MaxBatchesPerContainer; batch++)
            {
                IReadOnlyList<Extent> claimed = await _Db.Extents.ClaimNoncurrentForRetentionAsync(container.Id, retention, now, _BatchSize, token).ConfigureAwait(false);
                if (claimed.Count > 0) PepperXTelemetry.RecordVersioning(VersioningTelemetryKindEnum.VersionRemovedByRetention, claimed.Count, container.VersioningState);
                foreach (Extent extent in claimed)
                {
                    try
                    {
                        // A version a reader still leases is left Deleting; the janitor finishes it.
                        await _DeleteService.TryFinishTombstonedAsync(extent, token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (!(ex is OperationCanceledException))
                    {
                        _Logging?.Debug(_Header + "deferred extent " + extent.Id + " to the janitor: " + ex.Message);
                    }
                }

                removed += claimed.Count;
                if (claimed.Count < _BatchSize) break;
            }

            return removed;
        }

        private async Task<long> CleanMarkersAsync(Container container, CancellationToken token)
        {
            long removed = 0;
            for (int batch = 0; batch < _MaxBatchesPerContainer; batch++)
            {
                IReadOnlyList<Extent> claimed = await _Db.Extents.ClaimOrphanDeleteMarkersAsync(container.Id, _BatchSize, token).ConfigureAwait(false);
                if (claimed.Count > 0) PepperXTelemetry.RecordVersioning(VersioningTelemetryKindEnum.VersionRemovedByRetention, claimed.Count, container.VersioningState);
                removed += claimed.Count;
                if (claimed.Count < _BatchSize) break;
            }

            return removed;
        }

        #endregion
    }
}
