namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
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
    /// </summary>
    public sealed class ExpirySweeperService : IDisposable
    {
        #region Private-Members

        private readonly string _Header = "[ExpirySweeperService] ";
        private readonly IMetadataDatabaseDriver _Db;
        private readonly ObjectDeleteService _DeleteService;
        private readonly ExpirySettings _Settings;
        private readonly ObjectEventBus? _Events;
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
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public ExpirySweeperService(IMetadataDatabaseDriver db, ObjectDeleteService deleteService, PepperXSettings settings, ObjectEventBus? events = null, LoggingModule? logging = null)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _DeleteService = deleteService ?? throw new ArgumentNullException(nameof(deleteService));
            _Settings = settings.Expiry;
            _Events = events;
            _Logging = logging;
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
                        try
                        {
                            await _DeleteService.TryFinishTombstonedAsync(extent, token).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (!(ex is OperationCanceledException))
                        {
                            // The row is already Deleting; the janitor retries destruction.
                            _Logging?.Debug(_Header + "deferred extent " + extent.Id + " to the janitor: " + ex.Message);
                        }

                        if (_Events != null && _Events.Enabled)
                        {
                            string name = await ContainerNameAsync(extent.ContainerId, token).ConfigureAwait(false);
                            _Events.Publish(ObjectEventTypeEnum.Expired, extent.ContainerId, name, extent.Key, extent.Id, extent.SizeBytes, extent.ExpiresUtc);
                        }
                    }

                    if (claimed.Count < _Settings.SweepBatchSize) break;
                }

                __act?.SetTag("pepperx.swept", claimedTotal);
                if (claimedTotal > 0) _Logging?.Debug(_Header + "reclaimed " + claimedTotal + " expired object(s)");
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
