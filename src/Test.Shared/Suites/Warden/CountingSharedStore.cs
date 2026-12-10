namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Concurrent;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.SharedState;

    /// <summary>
    /// An in-memory <see cref="ISharedStore"/> that counts counter reads, for checking how often the shared rate
    /// limiter asks the store. Counters never expire. Several limiters may share one instance (replicas).
    /// </summary>
    public sealed class CountingSharedStore : ISharedStore
    {
        /// <summary>
        /// Counter reads so far.
        /// </summary>
        public int Reads
        {
            get
            {
                return _Reads;
            }
        }

        /// <inheritdoc />
        public bool Available { get; } = true;

        private readonly ConcurrentDictionary<string, long> _Counters = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, string> _Values = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        private int _Reads = 0;

        /// <inheritdoc />
        public Task<long> IncrementAsync(string key, TimeSpan window, CancellationToken token = default)
        {
            return IncrementAsync(key, 1, window, token);
        }

        /// <inheritdoc />
        public Task<long> IncrementAsync(string key, long amount, TimeSpan window, CancellationToken token = default)
        {
            return Task.FromResult(_Counters.AddOrUpdate(key, amount, (k, v) => v + amount));
        }

        /// <inheritdoc />
        public Task<string?> GetAsync(string key, CancellationToken token = default)
        {
            string? value;
            return Task.FromResult(_Values.TryGetValue(key, out value) ? value : null);
        }

        /// <inheritdoc />
        public Task SetAsync(string key, string value, TimeSpan timeToLive, CancellationToken token = default)
        {
            _Values[key] = value;
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task<bool> SetIfAbsentAsync(string key, string value, TimeSpan timeToLive, CancellationToken token = default)
        {
            return Task.FromResult(_Values.TryAdd(key, value));
        }

        /// <inheritdoc />
        public Task<bool> DeleteAsync(string key, CancellationToken token = default)
        {
            return Task.FromResult(_Values.TryRemove(key, out _) | _Counters.TryRemove(key, out _));
        }

        /// <inheritdoc />
        public Task<bool> PingAsync(CancellationToken token = default)
        {
            return Task.FromResult(true);
        }

        /// <inheritdoc />
        public Task<SharedCounter> ReadCounterAsync(string key, CancellationToken token = default)
        {
            Interlocked.Increment(ref _Reads);
            long count;
            SharedCounter counter = new SharedCounter();
            if (_Counters.TryGetValue(key, out count))
            {
                counter.Count = count;
                counter.TimeToLive = TimeSpan.FromMinutes(5);
            }

            return Task.FromResult(counter);
        }

        /// <inheritdoc />
        public Task PublishAsync(string channel, string message, CancellationToken token = default)
        {
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public IDisposable Subscribe(string channel, Action<string> onMessage, Action? onReconnect = null)
        {
            return new CancellationTokenSource();
        }
    }
}
