namespace PepperX.Warden.Core.Security
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.SharedState;
    using PepperX.Warden.Core.Telemetry;

    /// <summary>
    /// Failure counts in the shared state store (W4.10, D11), so a limit holds across replicas: a fixed window that
    /// starts at a key's first failure. While the store is unreachable, the fallback (per replica) counts instead.
    /// Thread-safe.
    /// </summary>
    public sealed class SharedRateLimiter : IRateLimiter
    {
        private const string _Prefix = "rl:";
        private readonly ISharedStore _Store;
        private readonly int _Attempts;
        private readonly TimeSpan _Window;
        private readonly IRateLimiter _Fallback;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="store">Shared store.</param>
        /// <param name="attempts">Failures allowed per window.</param>
        /// <param name="window">Window.</param>
        /// <param name="fallback">Per-replica limiter for when the store is unreachable.</param>
        public SharedRateLimiter(ISharedStore store, int attempts, TimeSpan window, IRateLimiter fallback)
        {
            _Store = store ?? throw new ArgumentNullException(nameof(store));
            ArgumentOutOfRangeException.ThrowIfLessThan(attempts, 1);
            if (window <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(window));
            _Attempts = attempts;
            _Window = window;
            _Fallback = fallback ?? throw new ArgumentNullException(nameof(fallback));
        }

        /// <inheritdoc />
        public async Task<TimeSpan?> CheckAsync(string key, CancellationToken token = default)
        {
            try
            {
                SharedCounter counter = await _Store.ReadCounterAsync(_Prefix + key, token).ConfigureAwait(false);
                if (counter.Count < _Attempts) return null;
                return counter.TimeToLive ?? _Window;
            }
            catch (SharedStoreException)
            {
                WardenTelemetry.RecordSharedStateCall("ratelimit_check", "fallback");
                return await _Fallback.CheckAsync(key, token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task RecordFailureAsync(string key, CancellationToken token = default)
        {
            try
            {
                await _Store.IncrementAsync(_Prefix + key, _Window, token).ConfigureAwait(false);
            }
            catch (SharedStoreException)
            {
                WardenTelemetry.RecordSharedStateCall("ratelimit_record", "fallback");
                await _Fallback.RecordFailureAsync(key, token).ConfigureAwait(false);
            }
        }
    }
}
