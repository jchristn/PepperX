namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Responses;

    /// <summary>
    /// Runs the registered readiness checks and tracks the draining flag. Checks run in parallel, each bounded by
    /// <see cref="CheckTimeoutMs"/>. A check that throws or times out counts as not ready. This type is thread-safe.
    /// </summary>
    public class ReadinessService
    {
        /// <summary>
        /// Time allowed for each check, in milliseconds. Default 2000, minimum 100, maximum 60000.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 100 to 60000.</exception>
        public int CheckTimeoutMs
        {
            get
            {
                return _CheckTimeoutMs;
            }
            set
            {
                if (value < 100 || value > 60000) throw new ArgumentOutOfRangeException(nameof(CheckTimeoutMs), "CheckTimeoutMs must be between 100 and 60000.");
                _CheckTimeoutMs = value;
            }
        }

        /// <summary>
        /// True once <see cref="BeginDraining"/> has been called. A draining instance reports not ready so the edge
        /// stops sending it new requests.
        /// </summary>
        public bool Draining
        {
            get
            {
                return Volatile.Read(ref _Draining) == 1;
            }
        }

        private readonly object _Lock = new object();
        private readonly List<IReadinessCheck> _Checks = new List<IReadinessCheck>();
        private int _CheckTimeoutMs = 2000;
        private int _Draining = 0;

        /// <summary>
        /// Instantiate the service with no checks.
        /// </summary>
        public ReadinessService()
        {
        }

        /// <summary>
        /// Register a check. Checks are reported in registration order.
        /// </summary>
        /// <param name="check">The check.</param>
        /// <exception cref="ArgumentNullException"><paramref name="check"/> is null.</exception>
        public void Add(IReadinessCheck check)
        {
            ArgumentNullException.ThrowIfNull(check);
            lock (_Lock)
            {
                _Checks.Add(check);
            }
        }

        /// <summary>
        /// Mark the instance as draining. Irreversible for the life of the process.
        /// </summary>
        public void BeginDraining()
        {
            Interlocked.Exchange(ref _Draining, 1);
        }

        /// <summary>
        /// Run every check and build the report.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The report. Never null.</returns>
        public async Task<ReadinessReport> CheckAsync(CancellationToken token)
        {
            List<IReadinessCheck> checks;
            lock (_Lock)
            {
                checks = new List<IReadinessCheck>(_Checks);
            }

            List<Task<ReadinessCheckResult>> tasks = new List<Task<ReadinessCheckResult>>();
            foreach (IReadinessCheck check in checks)
            {
                tasks.Add(RunOneAsync(check, token));
            }

            ReadinessCheckResult[] results = await Task.WhenAll(tasks).ConfigureAwait(false);

            ReadinessReport report = new ReadinessReport();
            report.Draining = Draining;
            report.Checks = new List<ReadinessCheckResult>(results);
            bool allReady = true;
            foreach (ReadinessCheckResult result in results)
            {
                if (!result.Ready) allReady = false;
            }

            report.Ready = allReady && !report.Draining;
            return report;
        }

        private async Task<ReadinessCheckResult> RunOneAsync(IReadinessCheck check, CancellationToken token)
        {
            Stopwatch stopwatch = Stopwatch.StartNew();
            ReadinessCheckResult result;
            using (CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                timeout.CancelAfter(_CheckTimeoutMs);
                try
                {
                    result = await check.CheckAsync(timeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    result = new ReadinessCheckResult(check.Name, false, "timed out after " + _CheckTimeoutMs + " ms");
                }
                catch (Exception ex) when (!(ex is OperationCanceledException))
                {
                    result = new ReadinessCheckResult(check.Name, false, ex.GetType().Name + ": " + ex.Message);
                }
            }

            result.Name = check.Name;
            result.DurationMs = stopwatch.Elapsed.TotalMilliseconds;
            return result;
        }
    }
}
