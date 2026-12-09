namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using SyslogLogging;

    /// <summary>
    /// Retention for accounting data (W6.3; <c>BACKEND_ARCHITECTURE.md</c>, Pruning): on an interval (default hourly), and
    /// once shortly after start, deletes request history older than its retention and audit records older than theirs.
    /// The retention providers are read on every pass, so settings changes apply without a restart. Every replica runs
    /// it; the deletes are idempotent, and W14.3's lease will make it a singleton. Failures are logged and retried on
    /// the next pass. Thread-safe.
    /// </summary>
    public sealed class AccountingPruner : IAsyncDisposable, IDisposable
    {
        /// <summary>
        /// Gate checked before each pass, or null to always run. The server passes "this replica holds the maintenance
        /// lease" (W14.3), so one replica prunes at a time.
        /// </summary>
        public Func<bool>? ShouldRun { get; set; } = null;

        /// <summary>
        /// Time between passes. Default 60 minutes; minimum 1 second.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is below 1 second.</exception>
        public TimeSpan Interval
        {
            get
            {
                return _Interval;
            }
            set
            {
                if (value < TimeSpan.FromSeconds(1)) throw new ArgumentOutOfRangeException(nameof(Interval), "Interval must be at least 1 second.");
                _Interval = value;
            }
        }

        /// <summary>
        /// Delay before the first pass after <see cref="Start"/>. Default 30 seconds; minimum 0.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
        public TimeSpan InitialDelay
        {
            get
            {
                return _InitialDelay;
            }
            set
            {
                if (value < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(InitialDelay), "InitialDelay cannot be negative.");
                _InitialDelay = value;
            }
        }

        /// <summary>
        /// Passes completed.
        /// </summary>
        public long Passes
        {
            get
            {
                return Interlocked.Read(ref _Passes);
            }
        }

        private const string _Header = "[AccountingPruner] ";
        private readonly DatabaseDriverBase _Database;
        private readonly Func<int> _HistoryRetentionDays;
        private readonly Func<int> _AuditRetentionDays;
        private readonly LoggingModule? _Logging;
        private readonly object _Lock = new object();
        private TimeSpan _Interval = TimeSpan.FromMinutes(60);
        private TimeSpan _InitialDelay = TimeSpan.FromSeconds(30);
        private CancellationTokenSource? _Cancel = null;
        private Task? _Loop = null;
        private long _Passes = 0;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <param name="historyRetentionDays">Returns the request history retention in days (minimum 1 is enforced).</param>
        /// <param name="auditRetentionDays">Returns the audit retention in days (minimum 1 is enforced).</param>
        /// <param name="logging">Logging module, or null.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public AccountingPruner(DatabaseDriverBase database, Func<int> historyRetentionDays, Func<int> auditRetentionDays, LoggingModule? logging = null)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
            _HistoryRetentionDays = historyRetentionDays ?? throw new ArgumentNullException(nameof(historyRetentionDays));
            _AuditRetentionDays = auditRetentionDays ?? throw new ArgumentNullException(nameof(auditRetentionDays));
            _Logging = logging;
        }

        /// <summary>
        /// Start the background loop. Calling it again does nothing.
        /// </summary>
        public void Start()
        {
            lock (_Lock)
            {
                if (_Loop != null) return;
                _Cancel = new CancellationTokenSource();
                CancellationToken token = _Cancel.Token;
                _Loop = Task.Run(() => LoopAsync(token));
            }
        }

        /// <summary>
        /// Run one pass now.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Request history entries plus audit records deleted.</returns>
        /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
        public async Task<long> RunOnceAsync(CancellationToken token = default)
        {
            DateTime now = DateTime.UtcNow;
            long history = await _Database.RequestHistory.PruneAsync(now.AddDays(-Math.Max(1, _HistoryRetentionDays())), token).ConfigureAwait(false);
            long audit = await _Database.AuditRecords.PruneAsync(now.AddDays(-Math.Max(1, _AuditRetentionDays())), token).ConfigureAwait(false);
            Interlocked.Increment(ref _Passes);
            if (history > 0 || audit > 0) _Logging?.Info(_Header + "pruned " + history + " request history entries and " + audit + " audit records");
            return history + audit;
        }

        /// <summary>
        /// Stop the loop.
        /// </summary>
        /// <returns>A task.</returns>
        public async ValueTask DisposeAsync()
        {
            Task? loop;
            CancellationTokenSource? cancel;
            lock (_Lock)
            {
                loop = _Loop;
                cancel = _Cancel;
                _Loop = null;
                _Cancel = null;
            }

            if (cancel == null) return;
            cancel.Cancel();
            if (loop != null)
            {
                try
                {
                    await loop.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
            }

            cancel.Dispose();
        }

        /// <summary>
        /// Stop the loop.
        /// </summary>
        public void Dispose()
        {
            DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        private async Task LoopAsync(CancellationToken token)
        {
            TimeSpan delay = _InitialDelay;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(delay, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                Func<bool>? gate = ShouldRun;
                if (gate != null && !gate()) continue;
                try
                {
                    await RunOnceAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _Logging?.Warn(_Header + "pass failed, retrying in " + _Interval + ": " + ex.GetType().Name + ": " + ex.Message);
                }

                delay = _Interval;
            }
        }
    }
}
