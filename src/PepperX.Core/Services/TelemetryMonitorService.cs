namespace PepperX.Core.Services
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.FileState;
    using PepperX.Core.Helpers;
    using PepperX.Core.Jobs;
    using PepperX.Core.Memory;
    using SyslogLogging;

    /// <summary>
    /// Background watcher behind the rate-limited log lines of M15-05 and the Durable keyspace gauge. Every
    /// <see cref="CheckInterval"/> it reads the Memory store's counters (never the command path) and, at most once
    /// per <see cref="LogInterval"/>, logs a warning for eviction pressure (keys evicted since the last line) and
    /// for writes refused for memory (OOM), each with the totals since the last line. In Durable mode it refreshes
    /// <c>pepperx.keyspace.keys</c> every <see cref="KeyspaceRefreshInterval"/>. Lines never name keys or values.
    /// </summary>
    public sealed class TelemetryMonitorService : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Registry that shows this service's loops, or null. Set it before the service starts.
        /// </summary>
        public LivenessRegistry? Liveness { get; set; } = null;

        /// <summary>
        /// How often counters are read. Default 5 seconds; at least 100 milliseconds.
        /// </summary>
        public TimeSpan CheckInterval
        {
            get
            {
                return _CheckInterval;
            }
            set
            {
                _CheckInterval = value < TimeSpan.FromMilliseconds(100) ? TimeSpan.FromMilliseconds(100) : value;
            }
        }

        /// <summary>
        /// Least time between two warnings of the same kind. Default 60 seconds; at least 100 milliseconds.
        /// </summary>
        public TimeSpan LogInterval
        {
            get
            {
                return _LogInterval;
            }
            set
            {
                _LogInterval = value < TimeSpan.FromMilliseconds(100) ? TimeSpan.FromMilliseconds(100) : value;
            }
        }

        /// <summary>
        /// How often the Durable keyspace gauge is refreshed. Default 60 seconds; at least one second.
        /// </summary>
        public TimeSpan KeyspaceRefreshInterval
        {
            get
            {
                return _KeyspaceRefreshInterval;
            }
            set
            {
                _KeyspaceRefreshInterval = value < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : value;
            }
        }

        /// <summary>
        /// The file state whose counts the gauges of <see cref="PepperX.Core.Telemetry.FileStateTelemetry"/> show, or null.
        /// </summary>
        public FileStateService? FileState { get; set; } = null;

        /// <summary>
        /// How often the file state gauges are refreshed. Default 15 seconds, the scrape interval; at least one second.
        /// </summary>
        public TimeSpan FileStateRefreshInterval
        {
            get
            {
                return _FileStateRefreshInterval;
            }
            set
            {
                _FileStateRefreshInterval = value < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : value;
            }
        }

        /// <summary>
        /// Eviction-pressure warnings logged since start.
        /// </summary>
        public long EvictionWarnings
        {
            get
            {
                return Interlocked.Read(ref _EvictionWarnings);
            }
        }

        /// <summary>
        /// OOM warnings logged since start.
        /// </summary>
        public long OomWarnings
        {
            get
            {
                return Interlocked.Read(ref _OomWarnings);
            }
        }

        #endregion

        #region Private-Members

        private LivenessHandle? _Live = null;
        private readonly string _Header = "[TelemetryMonitor] ";
        private readonly MemoryStore? _Store;
        private readonly StatisticsService? _Statistics;
        private readonly LoggingModule? _Logging;
        private readonly object _Sync = new object();
        private TimeSpan _CheckInterval = TimeSpan.FromSeconds(5);
        private TimeSpan _LogInterval = TimeSpan.FromSeconds(60);
        private TimeSpan _KeyspaceRefreshInterval = TimeSpan.FromSeconds(60);
        private TimeSpan _FileStateRefreshInterval = TimeSpan.FromSeconds(15);
        private DateTime _LastFileStateRefreshUtc = DateTime.MinValue;
        private Timer? _Timer;
        private int _Running;
        private bool _Disposed;

        private long _SeenEvictedKeys;
        private long _SeenEvictedBytes;
        private long _SeenOom;
        private long _PendingEvictedKeys;
        private long _PendingEvictedBytes;
        private long _PendingOom;
        private DateTime _LastEvictionLogUtc = DateTime.MinValue;
        private DateTime _LastOomLogUtc = DateTime.MinValue;
        private DateTime _LastKeyspaceRefreshUtc = DateTime.MinValue;
        private long _EvictionWarnings;
        private long _OomWarnings;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="store">The Memory store, or null in Durable mode.</param>
        /// <param name="statistics">Statistics service for the Durable keyspace refresh, or null.</param>
        /// <param name="logging">Logging module, or null.</param>
        public TelemetryMonitorService(MemoryStore? store, StatisticsService? statistics, LoggingModule? logging)
        {
            _Store = store;
            _Statistics = statistics;
            _Logging = logging;
            if (store != null)
            {
                _SeenEvictedKeys = store.Statistics.EvictedKeys;
                _SeenEvictedBytes = store.Statistics.EvictedBytes;
                _SeenOom = store.Statistics.OomRejections;
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Start the timer.
        /// </summary>
        public void Start()
        {
            lock (_Sync)
            {
                if (_Disposed) throw new ObjectDisposedException(nameof(TelemetryMonitorService));
                if (_Timer != null) return;
                _Live = Liveness?.Register("telemetry.monitor", "Counts keys and memory for the metrics, and warns of evictions.", _CheckInterval);
                _Timer = new Timer(_ => Tick(), null, _CheckInterval, _CheckInterval);
            }
        }

        /// <summary>
        /// Run one check now (the timer calls this; tests call it directly).
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task CheckAsync(CancellationToken token = default)
        {
            DateTime now = DateTime.UtcNow;
            if (_Store != null) CheckMemory(now);

            FileStateService? state = FileState;
            if (state != null && now - _LastFileStateRefreshUtc >= _FileStateRefreshInterval)
            {
                _LastFileStateRefreshUtc = now;
                try
                {
                    await state.PublishStatisticsAsync(token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _Logging?.Debug(_Header + "file state refresh failed: " + ex.Message);
                }
            }

            if (_Store == null && _Statistics != null && now - _LastKeyspaceRefreshUtc >= _KeyspaceRefreshInterval)
            {
                _LastKeyspaceRefreshUtc = now;
                try
                {
                    await _Statistics.GetDurableKeysByTypeAsync(token).ConfigureAwait(false);
                    await _Statistics.GetDurableSearchIndexCountAsync(token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _Logging?.Debug(_Header + "keyspace refresh failed: " + ex.Message);
                }
            }
        }

        /// <summary>
        /// Stop the timer.
        /// </summary>
        public void Dispose()
        {
            lock (_Sync)
            {
                if (_Disposed) return;
                _Disposed = true;
                _Timer?.Dispose();
                _Live?.Dispose();
                _Timer = null;
            }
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
                    await CheckAsync(CancellationToken.None).ConfigureAwait(false);
                    _Live?.Tick();
                }
                catch (Exception ex)
                {
                    _Live?.Fail(ex.Message);
                    _Logging?.Debug(_Header + "check failed: " + ex.Message);
                }
                finally
                {
                    Interlocked.Exchange(ref _Running, 0);
                }
            });
        }

        private void CheckMemory(DateTime now)
        {
            MemoryStore store = _Store!;
            long evictedKeys = store.Statistics.EvictedKeys;
            long evictedBytes = store.Statistics.EvictedBytes;
            long oom = store.Statistics.OomRejections;

            // CONFIG RESETSTAT zeroes the counters; start counting again from the new baseline.
            long keysDelta = evictedKeys >= _SeenEvictedKeys ? evictedKeys - _SeenEvictedKeys : evictedKeys;
            long bytesDelta = evictedBytes >= _SeenEvictedBytes ? evictedBytes - _SeenEvictedBytes : evictedBytes;
            long oomDelta = oom >= _SeenOom ? oom - _SeenOom : oom;
            _SeenEvictedKeys = evictedKeys;
            _SeenEvictedBytes = evictedBytes;
            _SeenOom = oom;
            _PendingEvictedKeys += keysDelta;
            _PendingEvictedBytes += bytesDelta;
            _PendingOom += oomDelta;

            string usage = "used " + store.Accountant.UsedBytes + " of " + store.MaxMemoryBytes + " bytes, policy " + EvictionPolicyNames.ToRedisName(store.EvictionPolicy);

            if (_PendingEvictedKeys > 0 && now - _LastEvictionLogUtc >= _LogInterval)
            {
                _Logging?.Warn(_Header + "eviction pressure: " + _PendingEvictedKeys + " keys (" + _PendingEvictedBytes + " bytes) evicted to stay under the memory limit since the last report; " + usage);
                _LastEvictionLogUtc = now;
                _PendingEvictedKeys = 0;
                _PendingEvictedBytes = 0;
                Interlocked.Increment(ref _EvictionWarnings);
            }

            if (_PendingOom > 0 && now - _LastOomLogUtc >= _LogInterval)
            {
                _Logging?.Warn(_Header + "out of memory: " + _PendingOom + " writes refused because they did not fit under the memory limit since the last report; " + usage + ". Raise Storage.Memory.MaxMemoryBytes or choose an evicting policy.");
                _LastOomLogUtc = now;
                _PendingOom = 0;
                Interlocked.Increment(ref _OomWarnings);
            }
        }

        #endregion
    }
}
