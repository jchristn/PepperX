namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Postgresql;
    using PepperX.Core.Database.Postgresql.Implementations;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;
    using PepperX.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// Background worker that reclaims expired objects. Each pass claims expired rows in batches (atomically
    /// moving them to the Deleting state and releasing their container counters), then destroys each claimed
    /// extent's file and row, publishing an <c>Expired</c> event for it. Expired objects are already invisible
    /// to readers before the sweeper runs; the sweeper only reclaims space.
    /// <para>
    /// Safe on any number of nodes: claims use <c>FOR UPDATE SKIP LOCKED</c>, so two sweepers never claim the
    /// same row, and an extent still being read is left in the Deleting state for the janitor to drain and
    /// destroy. Thread-safe; at most one pass runs at a time per instance.
    /// </para>
    /// <para>
    /// On PostgreSQL each pass also removes expired hash fields (M8-05): for each live hash holding fields past
    /// their expiry it takes the key's advisory lock without waiting (a key busy with a command is left for the
    /// next pass), deletes the expired fields, records the change once on the value
    /// (<see cref="PostgresqlStructuredValueMethods.TouchAsync"/>), and publishes <c>Modified</c> with command
    /// <c>hexpired</c>; a hash left with no fields is deleted (<c>Deleted</c>). The member count counts expired
    /// fields until they are removed here or by a write.
    /// </para>
    /// <para>
    /// Expired set members (D36) are removed the same way, publishing <c>Modified</c> with command <c>sexpired</c>;
    /// a set left with no members is deleted.
    /// </para>
    /// </summary>
    public sealed class ExpirySweeperService : IDisposable
    {
        #region Private-Members

        private readonly string _Header = "[ExpirySweeperService] ";
        private readonly IMetadataDatabaseDriver _Db;
        private readonly ObjectDeleteService _DeleteService;
        private readonly ExpirySettings _Settings;
        private readonly ObjectEventBus? _Events;
        private readonly StructuredSnapshotWriter? _Snapshots;
        private readonly LoggingModule? _Logging;
        private readonly Dictionary<string, string> _ContainerNames = new Dictionary<string, string>();
        private readonly object _NamesLock = new object();
        private Timer? _Timer;
        private int _Running;
        private bool _Disposed;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the sweeper.
        /// </summary>
        /// <param name="db">Metadata database driver.</param>
        /// <param name="deleteService">Delete service used to destroy claimed extents.</param>
        /// <param name="settings">Application settings (the <c>Expiry</c> section is used).</param>
        /// <param name="events">Optional event bus; when set, each reclaimed object publishes <c>Expired</c>.</param>
        /// <param name="logging">Optional logging module.</param>
        /// <param name="snapshots">Optional snapshot writer, told about hashes whose fields expired (otherwise any
        /// node's writer picks them up as stale).</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public ExpirySweeperService(IMetadataDatabaseDriver db, ObjectDeleteService deleteService, PepperXSettings settings, ObjectEventBus? events = null, LoggingModule? logging = null, StructuredSnapshotWriter? snapshots = null)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _DeleteService = deleteService ?? throw new ArgumentNullException(nameof(deleteService));
            _Settings = settings.Expiry;
            _Events = events;
            _Logging = logging;
            _Snapshots = snapshots;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Start periodic sweeping at <see cref="ExpirySettings.SweepIntervalSeconds"/>. Does nothing when the
        /// sweeper is disabled.
        /// </summary>
        public void Start()
        {
            if (!_Settings.SweeperEnabled) return;
            int intervalMs = _Settings.SweepIntervalSeconds * 1000;
            _Timer = new Timer(_ => Tick(), null, intervalMs, intervalMs);
        }

        /// <summary>
        /// Run one sweep pass now: claim and reclaim expired objects until a batch comes back short or
        /// <see cref="ExpirySettings.MaxBatchesPerPass"/> is reached.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The number of expired objects claimed in this pass.</returns>
        public async Task<int> RunOnceAsync(CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("expiry.sweep", ActivityKind.Internal);
            bool __ok = true;
            int claimedTotal = 0;
            try
            {
                for (int batch = 0; batch < _Settings.MaxBatchesPerPass; batch++)
                {
                    token.ThrowIfCancellationRequested();
                    IReadOnlyList<Extent> claimed = await _Db.Extents.ClaimExpiredAsync(_Settings.SweepBatchSize, token).ConfigureAwait(false);
                    claimedTotal += claimed.Count;

                    foreach (Extent extent in claimed)
                    {
                        // In a versioned container an expired string becomes a noncurrent version (with a delete
                        // marker, D2) and keeps its file; only a tombstoned row is reclaimed.
                        if (extent.State != ExtentStateEnum.Noncurrent)
                        {
                            try
                            {
                                await _DeleteService.TryFinishTombstonedAsync(extent, token).ConfigureAwait(false);
                            }
                            catch (Exception ex) when (!(ex is OperationCanceledException))
                            {
                                // The row is already Deleting; the janitor retries destruction.
                                _Logging?.Debug(_Header + "deferred extent " + extent.Id + " to the janitor: " + ex.Message);
                            }
                        }

                        if (_Events != null && _Events.Active)
                        {
                            string name = await ContainerNameAsync(extent.ContainerId, token).ConfigureAwait(false);
                            _Events.Publish(new ObjectEvent
                            {
                                EventType = ObjectEventTypeEnum.Expired,
                                ContainerId = extent.ContainerId,
                                ContainerName = name,
                                Key = extent.Key,
                                ExtentId = extent.Id,
                                SizeBytes = extent.SizeBytes,
                                ValueType = extent.ValueType,
                                Command = "expired",
                                ExpiresUtc = extent.ExpiresUtc,
                                TimestampUtc = DateTime.UtcNow
                            });
                        }
                    }

                    if (claimed.Count < _Settings.SweepBatchSize) break;
                }

                long fields = await SweepHashFieldsAsync(token).ConfigureAwait(false);
                long members = await SweepSetMembersAsync(token).ConfigureAwait(false);
                long samples = await SweepTimeSeriesRetentionAsync(token).ConfigureAwait(false);
                if (samples > 0) _Logging?.Debug(_Header + "trimmed " + samples + " time series sample(s) outside retention");

                __act?.SetTag("pepperx.swept", claimedTotal);
                __act?.SetTag("pepperx.swept_hash_fields", fields);
                __act?.SetTag("pepperx.swept_set_members", members);
                if (claimedTotal > 0) _Logging?.Debug(_Header + "reclaimed " + claimedTotal + " expired object(s)");
                if (fields > 0) _Logging?.Debug(_Header + "removed " + fields + " expired hash field(s)");
                if (members > 0) _Logging?.Debug(_Header + "removed " + members + " expired set member(s)");
                return claimedTotal;
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordExpirySweep(Stopwatch.GetElapsedTime(__ts).TotalSeconds, claimedTotal, __ok);
            }
        }

        /// <summary>
        /// Remove expired hash fields now (PostgreSQL only; a no-op on other drivers), in batches of
        /// <see cref="ExpirySettings.SweepBatchSize"/> hashes up to <see cref="ExpirySettings.MaxBatchesPerPass"/>.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The number of expired fields removed.</returns>
        public async Task<long> SweepHashFieldsAsync(CancellationToken token = default)
        {
            PostgresqlMetadataDatabaseDriver? pg = _Db as PostgresqlMetadataDatabaseDriver;
            if (pg == null) return 0;

            long removed = 0;
            for (int batch = 0; batch < _Settings.MaxBatchesPerPass; batch++)
            {
                token.ThrowIfCancellationRequested();
                List<Extent> candidates;
                await using (NpgsqlConnection connection = await pg.DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
                {
                    candidates = await pg.Hashes.ExpiredFieldCandidatesAsync(connection, _Settings.SweepBatchSize, token).ConfigureAwait(false);
                }

                foreach (Extent candidate in candidates)
                {
                    try
                    {
                        removed += await SweepHashAsync(pg, candidate, token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (!(ex is OperationCanceledException))
                    {
                        _Logging?.Debug(_Header + "hash field sweep of extent " + candidate.Id + " deferred: " + ex.Message);
                    }
                }

                if (candidates.Count < _Settings.SweepBatchSize) break;
            }
            return removed;
        }

        /// <summary>
        /// Remove expired set members now (D36; PostgreSQL only, a no-op on other drivers), in batches of
        /// <see cref="ExpirySettings.SweepBatchSize"/> sets up to <see cref="ExpirySettings.MaxBatchesPerPass"/>.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The number of expired members removed.</returns>
        public async Task<long> SweepSetMembersAsync(CancellationToken token = default)
        {
            PostgresqlMetadataDatabaseDriver? pg = _Db as PostgresqlMetadataDatabaseDriver;
            if (pg == null) return 0;

            long removed = 0;
            for (int batch = 0; batch < _Settings.MaxBatchesPerPass; batch++)
            {
                token.ThrowIfCancellationRequested();
                List<Extent> candidates;
                await using (NpgsqlConnection connection = await pg.DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
                {
                    candidates = await pg.Sets.ExpiredMemberCandidatesAsync(connection, _Settings.SweepBatchSize, token).ConfigureAwait(false);
                }

                foreach (Extent candidate in candidates)
                {
                    try
                    {
                        removed += await SweepHashAsync(pg, candidate, token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (!(ex is OperationCanceledException))
                    {
                        _Logging?.Debug(_Header + "set member sweep of extent " + candidate.Id + " deferred: " + ex.Message);
                    }
                }

                if (candidates.Count < _Settings.SweepBatchSize) break;
            }
            return removed;
        }

        /// <summary>
        /// Trim Durable time series to their retention (PostgreSQL only; a no-op on other drivers). Writes trim as
        /// they go; this catches series that are no longer written to. Each series is trimmed under its key lock
        /// (skipped when busy) in its own transaction; no event is published, as in Redis.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The number of samples removed.</returns>
        public async Task<long> SweepTimeSeriesRetentionAsync(CancellationToken token = default)
        {
            PostgresqlMetadataDatabaseDriver? pg = _Db as PostgresqlMetadataDatabaseDriver;
            if (pg == null) return 0;

            long removed = 0;
            for (int batch = 0; batch < _Settings.MaxBatchesPerPass; batch++)
            {
                token.ThrowIfCancellationRequested();
                List<Extent> candidates;
                await using (NpgsqlConnection connection = await pg.DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
                {
                    candidates = await PostgresqlTimeSeriesMethods.RetentionCandidatesAsync(connection, _Settings.SweepBatchSize, token).ConfigureAwait(false);
                }

                long batchRemoved = 0;
                foreach (Extent candidate in candidates)
                {
                    try
                    {
                        batchRemoved += await SweepSeriesAsync(pg, candidate, token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (!(ex is OperationCanceledException))
                    {
                        _Logging?.Debug(_Header + "retention sweep of extent " + candidate.Id + " deferred: " + ex.Message);
                    }
                }
                removed += batchRemoved;
                if (candidates.Count < _Settings.SweepBatchSize || batchRemoved == 0) break;
            }
            return removed;
        }

        /// <summary>
        /// Stop periodic sweeping.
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
                    _Logging?.Warn(_Header + "sweep pass failed: " + ex.Message);
                }
                finally
                {
                    Interlocked.Exchange(ref _Running, 0);
                }
            });
        }

        /// <summary>
        /// Remove one hash's expired fields, or one set's expired members (by the candidate's value type), under its
        /// key lock, in its own transaction; publish after commit.
        /// </summary>
        private async Task<long> SweepHashAsync(PostgresqlMetadataDatabaseDriver pg, Extent candidate, CancellationToken token)
        {
            MemberCountResult purged;
            StructuredValueCounters counters;
            Extent? tomb = null;
            bool isSet = candidate.ValueType == ValueTypeEnum.Set;
            VersionRetireOutcome? retired = null;
            ContainerVersioningStateEnum retiredIn = ContainerVersioningStateEnum.Unversioned;
            await using (NpgsqlConnection connection = await pg.DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            {
                await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
                {
                    long lockId = KeyLockOrder.LockId(candidate.ContainerId, candidate.Key);
                    if (!await pg.Hashes.TryKeyLockAsync(connection, tx, lockId, token).ConfigureAwait(false)) return 0;
                    if (isSet)
                    {
                        if (!await pg.Sets.IsLiveSetAsync(connection, tx, candidate.Id, token).ConfigureAwait(false)) return 0;
                        purged = await pg.Sets.PurgeExpiredAsync(connection, tx, candidate.Id, DateTime.UtcNow, token).ConfigureAwait(false);
                    }
                    else
                    {
                        if (!await pg.Hashes.IsLiveHashAsync(connection, tx, candidate.Id, token).ConfigureAwait(false)) return 0;
                        purged = await pg.Hashes.PurgeExpiredAsync(connection, tx, candidate.Id, token).ConfigureAwait(false);
                    }

                    if (purged.Count == 0) return 0;

                    counters = await pg.Structured.TouchAsync(connection, tx, candidate.Id, -purged.Count, -purged.Bytes, token).ConfigureAwait(false);
                    if (counters.MemberCount <= 0)
                    {
                        tomb = await pg.Hashes.TombstoneEmptyAsync(connection, tx, candidate.Id, token).ConfigureAwait(false);
                        if (tomb != null)
                        {
                            await PostgresqlExtentMethods.AdjustCountersAsync(connection, tx, candidate.ContainerId, -1, -tomb.SizeBytes, token).ConfigureAwait(false);
                            // A structured value emptied in a versioned container leaves a delete marker (D2).
                            ContainerVersioningStateEnum versioning = await PostgresqlVersioning.ReadStateAsync(connection, tx, candidate.ContainerId, token).ConfigureAwait(false);
                            if (PostgresqlVersioning.IsVersioned(versioning))
                            {
                                retired = await PostgresqlVersioning.RetireAsync(connection, tx, candidate.ContainerId, tomb.Key, versioning, RetireScopeEnum.All, false, true, false, token).ConfigureAwait(false);
                                retiredIn = versioning;
                            }
                        }
                    }
                    await tx.CommitAsync(token).ConfigureAwait(false);
                }
            }

            if (retired != null) PostgresqlVersioning.Record(retired, retiredIn);
            if (_Events != null && _Events.Active)
            {
                string name = await ContainerNameAsync(candidate.ContainerId, token).ConfigureAwait(false);
                _Events.Publish(HashEvent(ObjectEventTypeEnum.Modified, candidate, name, isSet ? "sexpired" : "hexpired", counters.Version, counters.MemberBytes));
                if (tomb != null) _Events.Publish(HashEvent(ObjectEventTypeEnum.Deleted, candidate, name, "del", tomb.Version, tomb.SizeBytes));
            }

            if (tomb != null)
            {
                try
                {
                    await _DeleteService.FinishTombstonedAsync(tomb, token).ConfigureAwait(false);
                }
                catch (Exception ex) when (!(ex is OperationCanceledException))
                {
                    // The row is already Deleting; the janitor retries destruction.
                    _Logging?.Debug(_Header + "deferred emptied hash " + tomb.Id + " to the janitor: " + ex.Message);
                }
            }
            else if (_Snapshots != null)
            {
                try
                {
                    await _Snapshots.NotifyChangedAsync(candidate.Id, token).ConfigureAwait(false);
                }
                catch (Exception ex) when (!(ex is OperationCanceledException))
                {
                    _Logging?.Debug(_Header + "snapshot notification for " + candidate.Id + " failed: " + ex.Message);
                }
            }
            return purged.Count;
        }

        private async Task<long> SweepSeriesAsync(PostgresqlMetadataDatabaseDriver pg, Extent candidate, CancellationToken token)
        {
            MemberCountResult? trimmed;
            await using (NpgsqlConnection connection = await pg.DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            {
                await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
                {
                    long lockId = KeyLockOrder.LockId(candidate.ContainerId, candidate.Key);
                    if (!await pg.Hashes.TryKeyLockAsync(connection, tx, lockId, token).ConfigureAwait(false)) return 0;
                    trimmed = await PostgresqlTimeSeriesMethods.SweepRetentionAsync(connection, tx, candidate, token).ConfigureAwait(false);
                    if (trimmed == null) return 0;
                    await pg.Structured.TouchAsync(connection, tx, candidate.Id, -trimmed.Count, trimmed.Bytes, token).ConfigureAwait(false);
                    await tx.CommitAsync(token).ConfigureAwait(false);
                }
            }

            if (_Snapshots != null)
            {
                try
                {
                    await _Snapshots.NotifyChangedAsync(candidate.Id, token).ConfigureAwait(false);
                }
                catch (Exception ex) when (!(ex is OperationCanceledException))
                {
                    _Logging?.Debug(_Header + "snapshot notification for " + candidate.Id + " failed: " + ex.Message);
                }
            }
            return trimmed.Count;
        }

        private static ObjectEvent HashEvent(ObjectEventTypeEnum type, Extent candidate, string containerName, string? command, long version, long sizeBytes)
        {
            return new ObjectEvent
            {
                EventType = type,
                ContainerId = candidate.ContainerId,
                ContainerName = containerName,
                Key = candidate.Key,
                ExtentId = candidate.Id,
                SizeBytes = sizeBytes,
                ValueType = candidate.ValueType,
                Command = command,
                Version = version,
                TimestampUtc = DateTime.UtcNow
            };
        }

        private async Task<string> ContainerNameAsync(string containerId, CancellationToken token)
        {
            lock (_NamesLock)
            {
                if (_ContainerNames.TryGetValue(containerId, out string? cached)) return cached;
            }

            Container? container = await _Db.Containers.ReadByIdAsync(containerId, token).ConfigureAwait(false);
            string name = container?.Name ?? String.Empty;
            lock (_NamesLock)
            {
                if (_ContainerNames.Count > 10000) _ContainerNames.Clear();
                _ContainerNames[containerId] = name;
            }
            return name;
        }

        #endregion
    }
}
