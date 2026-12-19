namespace PepperX.Warden.Core.Security
{
    using System;
    using System.Collections.Concurrent;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.SharedState;
    using PepperX.Warden.Core.Telemetry;

    /// <summary>
    /// Failure counts in the shared state store (W4.10, D11), so a limit holds across replicas: a fixed window that
    /// starts at a key's first failure. While the store is unreachable, the fallback (per replica) counts instead.
    /// </summary>
    /// <remarks>
    /// With a check reuse interval (UT-05), a key's answer from the store is reused on this replica for that long, so a
    /// busy key does not cost a round trip per request. A failure this replica records drops the key's reused answer,
    /// so the next check here reads the store again; failures on other replicas are seen here within the interval.
    /// Failures are always written to the store at once. Thread-safe.
    /// </remarks>
    public sealed class SharedRateLimiter : IRateLimiter
    {
        /// <summary>
        /// Most keys whose answers are reused; when full, they are all dropped.
        /// </summary>
        public const int MaxReusedChecks = 100000;

        /// <summary>
        /// How long a key's answer from the store is reused on this replica; zero reads the store on every check.
        /// </summary>
        public TimeSpan CheckReuse { get; }

        private const string _Prefix = "rl:";
        private readonly ISharedStore _Store;
        private readonly int _Attempts;
        private readonly TimeSpan _Window;
        private readonly IRateLimiter _Fallback;
        private readonly Func<DateTime> _Clock;
        private readonly ConcurrentDictionary<string, RateCheck> _Checks = new ConcurrentDictionary<string, RateCheck>(StringComparer.Ordinal);

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="store">Shared store.</param>
        /// <param name="attempts">Failures allowed per window.</param>
        /// <param name="window">Window.</param>
        /// <param name="fallback">Per-replica limiter for when the store is unreachable.</param>
        /// <param name="checkReuse">How long a key's answer is reused on this replica; null or zero to read the store on every check.</param>
        /// <param name="clock">Clock, or null for <see cref="DateTime.UtcNow"/>.</param>
        public SharedRateLimiter(ISharedStore store, int attempts, TimeSpan window, IRateLimiter fallback, TimeSpan? checkReuse = null, Func<DateTime>? clock = null)
        {
            _Store = store ?? throw new ArgumentNullException(nameof(store));
            ArgumentOutOfRangeException.ThrowIfLessThan(attempts, 1);
            if (window <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(window));
            if (checkReuse != null && checkReuse.Value < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(checkReuse));
            _Attempts = attempts;
            _Window = window;
            _Fallback = fallback ?? throw new ArgumentNullException(nameof(fallback));
            CheckReuse = checkReuse ?? TimeSpan.Zero;
            _Clock = clock ?? (() => DateTime.UtcNow);
        }

        /// <inheritdoc />
        public Task<TimeSpan?> CheckAsync(string key, CancellationToken token = default)
        {
            return CheckAsync(key, 1, token);
        }

        /// <inheritdoc />
        public async Task RememberAsync(string key, TimeSpan lifetime, CancellationToken token = default)
        {
            await _Fallback.RememberAsync(key, lifetime, token).ConfigureAwait(false);
            try
            {
                await _Store.SetAsync(key, "1", lifetime, token).ConfigureAwait(false);
            }
            catch (SharedStoreException)
            {
                WardenTelemetry.RecordSharedStateCall("ratelimit_remember", "fallback");
            }
        }

        /// <inheritdoc />
        public async Task<bool> IsRememberedAsync(string key, CancellationToken token = default)
        {
            if (await _Fallback.IsRememberedAsync(key, token).ConfigureAwait(false)) return true;
            try
            {
                return await _Store.GetAsync(key, token).ConfigureAwait(false) != null;
            }
            catch (SharedStoreException)
            {
                WardenTelemetry.RecordSharedStateCall("ratelimit_remembered", "fallback");
                return false;
            }
        }

        /// <inheritdoc />
        public async Task<TimeSpan?> CheckAsync(string key, int factor, CancellationToken token = default)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(factor, 1);
            DateTime now = _Clock();
            RateCheck? reused;
            if (CheckReuse > TimeSpan.Zero && _Checks.TryGetValue(key, out reused) && now < reused.ReuseUntilUtc)
            {
                if (reused.LimitedUntilUtc == null) return null;
                if (reused.LimitedUntilUtc.Value > now) return reused.LimitedUntilUtc.Value - now;
            }

            try
            {
                SharedCounter counter = await _Store.ReadCounterAsync(_Prefix + key, token).ConfigureAwait(false);
                TimeSpan? retry = counter.Count < (long)_Attempts * factor ? null : counter.TimeToLive ?? _Window;
                if (CheckReuse > TimeSpan.Zero)
                {
                    if (_Checks.Count >= MaxReusedChecks) _Checks.Clear();
                    _Checks[key] = new RateCheck(retry == null ? null : now + retry.Value, now + CheckReuse);
                }

                return retry;
            }
            catch (SharedStoreException)
            {
                WardenTelemetry.RecordSharedStateCall("ratelimit_check", "fallback");
                return await _Fallback.CheckAsync(key, factor, token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task RecordFailureAsync(string key, CancellationToken token = default)
        {
            _Checks.TryRemove(key, out _);
            try
            {
                await _Store.IncrementAsync(_Prefix + key, _Window, token).ConfigureAwait(false);
            }
            catch (SharedStoreException)
            {
                WardenTelemetry.RecordSharedStateCall("ratelimit_record", "fallback");
                await _Fallback.RecordFailureAsync(key, token).ConfigureAwait(false);
            }
            finally
            {
                // A check that read the store while the increment was in flight may have stored an answer from before it.
                _Checks.TryRemove(key, out _);
            }
        }
    }
}
