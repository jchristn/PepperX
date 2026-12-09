namespace PepperX.Warden.Core.Security
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Fixed-window failure counter in process memory (W4.10 fallback). A key is limited once it reaches the attempt
    /// count within a window, until the window ends. Holds at most a bounded number of keys. Thread-safe.
    /// </summary>
    public class InMemoryRateLimiter : IRateLimiter
    {
        private const int _MaxKeys = 100000;
        private readonly int _Attempts;
        private readonly TimeSpan _Window;
        private readonly Func<DateTime> _Clock;
        private readonly ConcurrentDictionary<string, RateWindow> _Windows = new ConcurrentDictionary<string, RateWindow>(StringComparer.Ordinal);

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="attempts">Failures allowed per window; at least 1.</param>
        /// <param name="window">Window length; positive.</param>
        /// <param name="clock">Clock, or null for <see cref="DateTime.UtcNow"/>.</param>
        public InMemoryRateLimiter(int attempts, TimeSpan window, Func<DateTime>? clock = null)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(attempts, 1);
            if (window <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(window));
            _Attempts = attempts;
            _Window = window;
            _Clock = clock ?? (() => DateTime.UtcNow);
        }

        /// <inheritdoc />
        public Task<TimeSpan?> CheckAsync(string key, CancellationToken token = default)
        {
            TimeSpan retryAfter;
            return Task.FromResult<TimeSpan?>(IsLimited(key, out retryAfter) ? retryAfter : null);
        }

        /// <inheritdoc />
        public Task RecordFailureAsync(string key, CancellationToken token = default)
        {
            RecordFailure(key);
            return Task.CompletedTask;
        }

        /// <summary>
        /// Whether a key is over its limit.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="retryAfter">Time until the window resets, when limited.</param>
        /// <returns>True when limited.</returns>
        public bool IsLimited(string key, out TimeSpan retryAfter)
        {
            retryAfter = TimeSpan.Zero;
            RateWindow? w;
            if (!_Windows.TryGetValue(key, out w)) return false;
            DateTime now = _Clock();
            lock (w)
            {
                if (now >= w.StartUtc + _Window) return false;
                if (w.Count < _Attempts) return false;
                retryAfter = w.StartUtc + _Window - now;
                return true;
            }
        }

        /// <summary>
        /// Count a failure.
        /// </summary>
        /// <param name="key">Key.</param>
        public void RecordFailure(string key)
        {
            DateTime now = _Clock();
            if (_Windows.Count >= _MaxKeys) Sweep(now);
            RateWindow w = _Windows.GetOrAdd(key, _ => new RateWindow(now));
            lock (w)
            {
                if (now >= w.StartUtc + _Window)
                {
                    w.StartUtc = now;
                    w.Count = 0;
                }

                w.Count++;
            }
        }

        private void Sweep(DateTime now)
        {
            List<string> expired = new List<string>();
            foreach (KeyValuePair<string, RateWindow> kv in _Windows)
            {
                if (now >= kv.Value.StartUtc + _Window) expired.Add(kv.Key);
            }

            foreach (string k in expired) _Windows.TryRemove(k, out _);
        }
    }
}
