namespace PepperX.Warden.Core.SharedState
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.SharedState;

    /// <summary>
    /// Warden's shared store (<see cref="ISharedStore"/>, the reserved container on the nodes) as the embedded
    /// Switchboard's host-supplied store (Switchboard 7.2.0 <c>SwitchboardHostOptions.LearnedAffinityStore</c>), so a
    /// learned <c>MCP-Session-Id</c> route recorded by one Warden replica is seen by every other (W10.5). Keys get the
    /// <see cref="KeyPrefix"/> under Warden's own prefix. Store failures surface as
    /// <see cref="SharedStateStoreException"/>; Switchboard bounds each call with its own timeout and never disposes the
    /// store, so disposing this adapter leaves the inner store open. Thread-safe.
    /// </summary>
    public sealed class SwitchboardStateStore : ISharedStateStore
    {
        /// <summary>
        /// Prefix of every key Switchboard writes, below Warden's own <see cref="RespSharedStore.KeyPrefix"/>.
        /// </summary>
        public const string KeyPrefix = "sb:";

        /// <summary>
        /// Store name reported to Switchboard (telemetry label and <c>host:warden</c>).
        /// </summary>
        public const string StoreName = "warden";

        /// <inheritdoc />
        public string Name
        {
            get
            {
                return StoreName;
            }
        }

        /// <inheritdoc />
        public bool IsShared
        {
            get
            {
                return true;
            }
        }

        /// <inheritdoc />
        public bool IsAvailable
        {
            get
            {
                return _Store.Available;
            }
        }

        private readonly ISharedStore _Store;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="store">Warden's shared store.</param>
        /// <exception cref="ArgumentNullException"><paramref name="store"/> is null.</exception>
        public SwitchboardStateStore(ISharedStore store)
        {
            _Store = store ?? throw new ArgumentNullException(nameof(store));
        }

        /// <inheritdoc />
        public async Task<bool> PingAsync(CancellationToken token = default)
        {
            return await _Store.PingAsync(token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<string?> GetAsync(string key, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(key);
            try
            {
                return await _Store.GetAsync(KeyPrefix + key, token).ConfigureAwait(false);
            }
            catch (SharedStoreException e)
            {
                throw Failure("get", e);
            }
        }

        /// <inheritdoc />
        public async Task SetAsync(string key, string value, TimeSpan timeToLive, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(key);
            ArgumentNullException.ThrowIfNull(value);
            if (timeToLive <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(timeToLive), "The time-to-live must be positive.");
            try
            {
                await _Store.SetAsync(KeyPrefix + key, value, timeToLive, token).ConfigureAwait(false);
            }
            catch (SharedStoreException e)
            {
                throw Failure("set", e);
            }
        }

        /// <inheritdoc />
        public async Task<bool> SetIfAbsentAsync(string key, string value, TimeSpan timeToLive, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(key);
            ArgumentNullException.ThrowIfNull(value);
            if (timeToLive <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(timeToLive), "The time-to-live must be positive.");
            try
            {
                return await _Store.SetIfAbsentAsync(KeyPrefix + key, value, timeToLive, token).ConfigureAwait(false);
            }
            catch (SharedStoreException e)
            {
                throw Failure("setnx", e);
            }
        }

        /// <inheritdoc />
        public async Task<long> IncrementAsync(string key, long amount, TimeSpan timeToLive, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(key);
            if (timeToLive <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(timeToLive), "The time-to-live must be positive.");
            try
            {
                return await _Store.IncrementAsync(KeyPrefix + key, amount, timeToLive, token).ConfigureAwait(false);
            }
            catch (SharedStoreException e)
            {
                throw Failure("incr", e);
            }
        }

        /// <inheritdoc />
        public async Task<bool> DeleteAsync(string key, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(key);
            try
            {
                return await _Store.DeleteAsync(KeyPrefix + key, token).ConfigureAwait(false);
            }
            catch (SharedStoreException e)
            {
                throw Failure("del", e);
            }
        }

        /// <summary>
        /// Does nothing: the inner store belongs to Warden.
        /// </summary>
        public void Dispose()
        {
        }

        private static SharedStateStoreException Failure(string operation, SharedStoreException inner)
        {
            return new SharedStateStoreException(StoreName, operation, "The Warden shared store failed: " + inner.Message, inner);
        }
    }
}
