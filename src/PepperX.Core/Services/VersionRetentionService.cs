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
    using PepperX.Core.Models;
    using PepperX.Core.Responses;
    using PepperX.Core.Settings;
    using PepperX.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// Version retention (S3_VERSIONING_PLAN.md V4, D4): on a timer
    /// (<see cref="StorageSettings.VersionRetentionSweepIntervalSeconds"/>), permanently deletes the noncurrent versions
    /// each container's retention settings no longer keep, and, with
    /// <see cref="Container.ExpiredObjectDeleteMarkerCleanup"/>, delete markers that are the only remaining version of
    /// their key. <see cref="Container.NoncurrentVersionExpirationDays"/> is measured from when a version became
    /// noncurrent; <see cref="Container.NewerNoncurrentVersions"/> keeps the newest N noncurrent versions of a key; with
    /// both set, a version goes only when both rules say so. Hosted like <see cref="ExpirySweeperService"/>. In Durable
    /// mode one node runs each pass (a session advisory lock elects it); the claims also skip rows another node holds.
    /// </summary>
    public sealed class VersionRetentionService : IDisposable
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

        private const long _LeaderLockId = 0x5045505845525652L;
        private readonly string _Header = "[VersionRetentionService] ";
        private readonly IMetadataDatabaseDriver _Db;
        private readonly ObjectDeleteService _DeleteService;
        private readonly StorageSettings _Settings;
        private readonly LoggingModule? _Logging;
        private readonly Func<DateTime> _Clock;
        private int _BatchSize = 500;
        private int _MaxBatchesPerContainer = 100;
        private Timer? _Timer;
        private int _Running;
        private bool _Disposed;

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
        /// Start the periodic pass.
        /// </summary>
        public void Start()
        {
            int intervalMs = _Settings.VersionRetentionSweepIntervalSeconds * 1000;
            _Timer = new Timer(_ => Tick(), null, intervalMs, intervalMs);
        }

        /// <summary>
        /// Run one retention pass over every container that has noncurrent versions or delete markers. In Durable mode,
        /// returns zero without doing anything when another node is running a pass.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Versions and markers removed.</returns>
        public async Task<long> RunOnceAsync(CancellationToken token = default)
        {
            PostgresqlMetadataDatabaseDriver? pg = _Db as PostgresqlMetadataDatabaseDriver;
            if (pg == null) return await PassAsync(token).ConfigureAwait(false);

            await using (NpgsqlConnection leader = await pg.DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            {
                bool elected;
                await using (NpgsqlCommand take = new NpgsqlCommand("SELECT pg_try_advisory_lock(@id);", leader))
                {
                    take.Parameters.AddWithValue("id", _LeaderLockId);
                    elected = (bool)(await take.ExecuteScalarAsync(token).ConfigureAwait(false) ?? false);
                }

                if (!elected)
                {
                    _Logging?.Debug(_Header + "another node is running the retention pass");
                    return 0;
                }

                try
                {
                    return await PassAsync(token).ConfigureAwait(false);
                }
                finally
                {
                    await using (NpgsqlCommand release = new NpgsqlCommand("SELECT pg_advisory_unlock(@id);", leader))
                    {
                        release.Parameters.AddWithValue("id", _LeaderLockId);
                        await release.ExecuteScalarAsync(CancellationToken.None).ConfigureAwait(false);
                    }
                }
            }
        }

        /// <summary>
        /// Apply one container's retention settings now, without leader election (the claims skip rows another node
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

        /// <summary>
        /// Stop the timer.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Timer?.Dispose();
            _Timer = null;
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
                    await RunOnceAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _Logging?.Warn(_Header + "retention pass failed: " + ex.Message);
                }
                finally
                {
                    Interlocked.Exchange(ref _Running, 0);
                }
            });
        }

        private async Task<long> PassAsync(CancellationToken token)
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
                    removed += await ApplyAsync(container, now, token).ConfigureAwait(false);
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
