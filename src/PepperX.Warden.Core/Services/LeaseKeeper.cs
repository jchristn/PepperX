namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;

    /// <summary>
    /// Keeps this replica's leases (W14.3): each tick takes or renews every tracked lease for
    /// <see cref="Lifetime"/> (default 30 s); the server ticks every <see cref="RenewInterval"/> (default 10 s). A lease
    /// counts as held only until the expiry computed from the time the tick started, so a replica that stalls stops
    /// believing it holds the lease before another can take it. Thread-safe.
    /// </summary>
    public sealed class LeaseKeeper
    {
        /// <summary>
        /// This replica's holder ID.
        /// </summary>
        public string HolderId { get; }

        /// <summary>
        /// Lease lifetime.
        /// </summary>
        public TimeSpan Lifetime { get; }

        /// <summary>
        /// Interval between ticks.
        /// </summary>
        public TimeSpan RenewInterval { get; }

        private readonly DatabaseDriverBase _Database;
        private readonly Func<DateTime> _Clock;
        private readonly ConcurrentDictionary<string, DateTime> _Held = new ConcurrentDictionary<string, DateTime>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, bool> _Tracked = new ConcurrentDictionary<string, bool>(StringComparer.Ordinal);

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <param name="holderId">Holder ID, or null for the machine name plus a random suffix.</param>
        /// <param name="lifetime">Lease lifetime, or null for 30 s.</param>
        /// <param name="renewInterval">Tick interval, or null for 10 s; less than the lifetime.</param>
        /// <param name="clock">Clock, or null for <see cref="DateTime.UtcNow"/>.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The interval is not less than the lifetime.</exception>
        public LeaseKeeper(DatabaseDriverBase database, string? holderId = null, TimeSpan? lifetime = null, TimeSpan? renewInterval = null, Func<DateTime>? clock = null)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
            HolderId = String.IsNullOrEmpty(holderId) ? NewHolderId() : holderId;
            if (HolderId.Length > 128) HolderId = HolderId.Substring(0, 128);
            Lifetime = lifetime ?? TimeSpan.FromSeconds(30);
            RenewInterval = renewInterval ?? TimeSpan.FromSeconds(10);
            if (RenewInterval <= TimeSpan.Zero || RenewInterval >= Lifetime) throw new ArgumentOutOfRangeException(nameof(renewInterval), "The renew interval must be positive and less than the lifetime.");
            _Clock = clock ?? (() => DateTime.UtcNow);
        }

        /// <summary>
        /// Track a lease; the next tick tries to take it.
        /// </summary>
        /// <param name="name">Lease name, 1 to 64 characters.</param>
        public void Track(string name)
        {
            ArgumentException.ThrowIfNullOrEmpty(name);
            if (name.Length > 64) throw new ArgumentOutOfRangeException(nameof(name), "Lease names are at most 64 characters.");
            _Tracked[name] = true;
        }

        /// <summary>
        /// Whether this replica holds a lease now.
        /// </summary>
        /// <param name="name">Lease name.</param>
        /// <returns>True while held and not past its locally computed expiry.</returns>
        public bool IsHeld(string name)
        {
            DateTime until;
            return _Held.TryGetValue(name, out until) && _Clock() < until;
        }

        /// <summary>
        /// Take or renew every tracked lease once.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        public async Task TickAsync(CancellationToken token = default)
        {
            foreach (string name in new List<string>(_Tracked.Keys))
            {
                DateTime started = _Clock();
                DateTime expires = started + Lifetime;
                bool held;
                try
                {
                    held = await _Database.Leases.TryAcquireAsync(name, HolderId, started, expires, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception)
                {
                    held = false;
                }

                if (held) _Held[name] = expires;
                else _Held.TryRemove(name, out _);
            }
        }

        /// <summary>
        /// Give up every lease held, so another replica can take over at once.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        public async Task ReleaseAllAsync(CancellationToken token = default)
        {
            foreach (string name in new List<string>(_Held.Keys))
            {
                _Held.TryRemove(name, out _);
                await _Database.Leases.ReleaseAsync(name, HolderId, token).ConfigureAwait(false);
            }
        }

        private static string NewHolderId()
        {
            return Environment.MachineName + "-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();
        }
    }
}
