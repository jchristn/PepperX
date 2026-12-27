namespace PepperX.Core.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Jobs;
    using PepperX.Core.Settings;
    using PepperX.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// Drains the recorder every <c>Analytics.FlushIntervalSeconds</c> (and on every minute boundary) into the
    /// four tiers through an <see cref="AnalyticsMinuteFlusher"/> and an <see cref="AnalyticsRollupWriter"/>,
    /// writes captured slow requests, and on a stop completes the open minute so nothing recorded is lost
    /// (M25.3). In Durable mode it seeds the writer from the store first, so a restart in the middle of a bucket
    /// neither drops nor double counts.
    /// </summary>
    public sealed class AnalyticsFlushService : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Registry that shows this service's loops, or null. Set it before the service starts.
        /// </summary>
        public LivenessRegistry? Liveness { get; set; } = null;

        /// <summary>
        /// The writer.
        /// </summary>
        public AnalyticsRollupWriter Writer
        {
            get
            {
                return _Writer;
            }
        }

        /// <summary>
        /// Time of the most recent successful flush, UTC, or <see cref="DateTime.MinValue"/>.
        /// </summary>
        public DateTime LastFlushUtc
        {
            get
            {
                return new DateTime(Interlocked.Read(ref _LastFlushTicks), DateTimeKind.Utc);
            }
        }

        /// <summary>
        /// Flushes that failed since start.
        /// </summary>
        public long FailedFlushes
        {
            get
            {
                return Interlocked.Read(ref _FailedFlushes);
            }
        }

        /// <summary>
        /// Flushes that succeeded since start.
        /// </summary>
        public long Flushes
        {
            get
            {
                return Interlocked.Read(ref _Flushes);
            }
        }

        #endregion

        #region Private-Members

        private readonly string _Header = "[AnalyticsFlushService] ";
        private readonly AnalyticsRecorder _Recorder;
        private readonly IAnalyticsStore _Store;
        private readonly AnalyticsSettings _Settings;
        private readonly AnalyticsRollupWriter _Writer;
        private readonly LoggingModule? _Logging;
        private readonly SemaphoreSlim _SlowGate = new SemaphoreSlim(1, 1);
        private AnalyticsMinuteFlusher? _Flusher;
        private CancellationTokenSource? _Cts;
        private Task? _Loop;
        private long _LastFlushTicks = DateTime.MinValue.Ticks;
        private long _FailedFlushes = 0;
        private long _Flushes = 0;
        private bool _Disposed = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="recorder">Recorder.</param>
        /// <param name="store">Store.</param>
        /// <param name="settings">Live analytics settings.</param>
        /// <param name="nodeId">Node id.</param>
        /// <param name="resolveContainer">Container name to id, or null to keep names.</param>
        /// <param name="logging">Logging module.</param>
        public AnalyticsFlushService(AnalyticsRecorder recorder, IAnalyticsStore store, AnalyticsSettings settings, string nodeId, Func<string, CancellationToken, Task<string?>>? resolveContainer, LoggingModule? logging)
        {
            _Recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
            _Store = store ?? throw new ArgumentNullException(nameof(store));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Logging = logging;
            _Writer = new AnalyticsRollupWriter(store, nodeId, resolveContainer) { TopKeysPerContainer = settings.TopKeysPerContainer };
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Seed the writer from the store (when <paramref name="seed"/> is set) and start the flush loop.
        /// </summary>
        /// <param name="seed">Read this node's open buckets back first (Durable mode).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task StartAsync(bool seed, CancellationToken token)
        {
            DateTime now = DateTime.UtcNow;
            if (seed)
            {
                try
                {
                    int seeded = await _Writer.SeedAsync(now, token).ConfigureAwait(false);
                    if (seeded > 0) _Logging?.Info(_Header + "continued " + seeded + " open bucket(s) from the store");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _Logging?.Warn(_Header + "could not read open buckets back: " + ex.Message);
                }
            }

            _Flusher = new AnalyticsMinuteFlusher(_Recorder, _Writer, now) { PublishOpenMinute = true };
            _Cts = new CancellationTokenSource();
            _Loop = Task.Run(() => LoopAsync(_Cts.Token));
        }

        /// <summary>
        /// Flush now: drain the recorder into the tiers and write captured slow requests. Failures are counted and
        /// logged; the flusher offers a failed completed minute again on the next flush.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the flush succeeded.</returns>
        public async Task<bool> FlushNowAsync(CancellationToken token = default)
        {
            AnalyticsMinuteFlusher? flusher = _Flusher;
            if (flusher == null) return false;
            long started = Stopwatch.GetTimestamp();
            bool ok = true;
            try
            {
                await flusher.FlushAsync(DateTime.UtcNow, token).ConfigureAwait(false);
                await FlushSlowRequestsAsync(token).ConfigureAwait(false);
                Interlocked.Exchange(ref _LastFlushTicks, DateTime.UtcNow.Ticks);
                Interlocked.Increment(ref _Flushes);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                ok = false;
            }
            catch (ObjectDisposedException)
            {
                ok = false;
            }
            catch (Exception ex)
            {
                ok = false;
                Interlocked.Increment(ref _FailedFlushes);
                _Logging?.Warn(_Header + "flush failed: " + ex.Message);
            }
            AnalyticsTelemetry.RecordFlush(Stopwatch.GetElapsedTime(started).TotalSeconds, ok);
            AnalyticsTelemetry.ReportOverflow(_Recorder.OverflowedSeries, _Recorder.OverflowedContainers);
            return ok;
        }

        /// <summary>
        /// Stop the loop and complete the open minute.
        /// </summary>
        /// <returns>Task.</returns>
        public async Task StopAsync()
        {
            try { _Cts?.Cancel(); } catch (ObjectDisposedException) { }
            if (_Loop != null)
            {
                try
                {
                    await _Loop.ConfigureAwait(false);
                }
                catch (Exception)
                {
                }
            }

            AnalyticsMinuteFlusher? flusher = _Flusher;
            if (flusher != null)
            {
                try
                {
                    using (CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
                    {
                        await flusher.CompleteAsync(DateTime.UtcNow, timeout.Token).ConfigureAwait(false);
                        await FlushSlowRequestsAsync(timeout.Token).ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    _Logging?.Warn(_Header + "final flush failed: " + ex.Message);
                }
            }
        }

        /// <summary>
        /// Delete the per-tier rows and slow requests past their retention.
        /// </summary>
        /// <param name="nowUtc">Now, UTC.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows deleted.</returns>
        public async Task<long> PruneAsync(DateTime nowUtc, CancellationToken token)
        {
            Dictionary<int, DateTime> cutoffs = new Dictionary<int, DateTime>();
            foreach (int tier in AnalyticsTiers.Minutes) cutoffs[tier] = AnalyticsTiers.Floor(nowUtc - AnalyticsTiers.Retention(_Settings, tier), tier);
            DateTime slowCutoff = nowUtc.AddDays(-_Settings.SlowRequestRetentionDays);
            return await _Store.PruneAsync(cutoffs, slowCutoff, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Apply live settings.
        /// </summary>
        /// <param name="settings">Analytics settings.</param>
        public void ApplySettings(AnalyticsSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            _Writer.TopKeysPerContainer = settings.TopKeysPerContainer;
        }

        /// <summary>
        /// Stop without flushing and release resources.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            try { _Cts?.Cancel(); } catch (ObjectDisposedException) { }
            _Cts?.Dispose();
            _Flusher?.Dispose();
            _SlowGate.Dispose();
        }

        #endregion

        #region Private-Methods

        private async Task LoopAsync(CancellationToken token)
        {
            using LivenessHandle? live = Liveness?.Register("analytics.flush", "Writes the analytics this controller recorded.", TimeSpan.FromSeconds(Math.Clamp(_Settings.FlushIntervalSeconds, 1, 60)));
            while (!token.IsCancellationRequested)
            {
                try
                {
                    DateTime now = DateTime.UtcNow;
                    DateTime next = AnalyticsMinuteFlusher.GetNextFlushUtc(now, Math.Clamp(_Settings.FlushIntervalSeconds, 1, 60));
                    TimeSpan wait = next - now;
                    if (wait > TimeSpan.Zero) await Task.Delay(wait, token).ConfigureAwait(false);
                    if (await FlushNowAsync(token).ConfigureAwait(false)) live?.Tick();
                    else live?.Fail("The last flush failed.");
                    if (live != null) live.ExpectedInterval = TimeSpan.FromSeconds(Math.Clamp(_Settings.FlushIntervalSeconds, 1, 60));
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    live?.Fail(ex.Message);
                    _Logging?.Warn(_Header + "loop error: " + ex.Message);
                }
            }
        }

        private async Task FlushSlowRequestsAsync(CancellationToken token)
        {
            await _SlowGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                List<AnalyticsSlowRequest> slow = new List<AnalyticsSlowRequest>();
                _Recorder.DrainSlowRequests(slow);
                if (slow.Count == 0) return;
                await _Writer.ResolveSlowRequestsAsync(slow, token).ConfigureAwait(false);
                await _Store.WriteSlowRequestsAsync(slow, token).ConfigureAwait(false);
            }
            finally
            {
                _SlowGate.Release();
            }
        }

        #endregion
    }
}
