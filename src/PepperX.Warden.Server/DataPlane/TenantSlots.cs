namespace PepperX.Warden.Server.DataPlane
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// The share of one tenant in the requests that Warden sends to its nodes at once: half of a node's
    /// <c>Backend.MaxParallelRequests</c>, at least one. A tenant that holds its share, for example with downloads that
    /// its clients read slowly, cannot take the rest of a node from other tenants. A request is released when Switchboard
    /// reports it finished, or after <see cref="LeaseLifetime"/> should that report be lost. Thread-safe.
    /// </summary>
    internal sealed class TenantSlots
    {
        #region Internal-Members

        /// <summary>
        /// How long a request counts at most. Switchboard drops completion reports when its queue is full; a request whose
        /// report was lost stops counting after this time.
        /// </summary>
        internal static readonly TimeSpan LeaseLifetime = TimeSpan.FromMinutes(10);

        /// <summary>
        /// Requests one tenant may have under way at once.
        /// </summary>
        internal int Share { get; }

        #endregion

        #region Private-Members

        private readonly ConcurrentDictionary<string, SemaphoreSlim> _Tenants = new ConcurrentDictionary<string, SemaphoreSlim>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, TenantSlotLease> _Leases = new ConcurrentDictionary<string, TenantSlotLease>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="maxParallelRequests">The most requests Warden sends to one node at once.</param>
        /// <exception cref="ArgumentOutOfRangeException">The number is less than 1.</exception>
        internal TenantSlots(int maxParallelRequests)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(maxParallelRequests, 1);
            Share = Math.Max(1, maxParallelRequests / 2);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Take a slot of the tenant for a request, waiting for one of its own requests to end for at most
        /// <paramref name="wait"/>.
        /// </summary>
        /// <param name="tenantId">Tenant, or the empty string for a principal without one.</param>
        /// <param name="requestId">Switchboard's request ID, which its completion report names.</param>
        /// <param name="wait">The longest wait.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the request has a slot.</returns>
        internal async Task<bool> EnterAsync(string tenantId, string requestId, TimeSpan wait, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(tenantId);
            ArgumentException.ThrowIfNullOrEmpty(requestId);
            SemaphoreSlim slots = _Tenants.GetOrAdd(tenantId, _ => new SemaphoreSlim(Share, Share));
            if (!await slots.WaitAsync(wait, token).ConfigureAwait(false))
            {
                // Lost reports would keep the tenant out for good, so their slots come back here.
                if (Expire(slots) == 0 || !await slots.WaitAsync(TimeSpan.Zero, token).ConfigureAwait(false)) return false;
            }

            TenantSlotLease lease = new TenantSlotLease(slots, Stopwatch.GetTimestamp());
            if (!_Leases.TryAdd(requestId, lease)) lease.Release();
            return true;
        }

        /// <summary>
        /// A request ended: its slot is free again. A request without a slot is ignored.
        /// </summary>
        /// <param name="requestId">Switchboard's request ID.</param>
        internal void Exit(string? requestId)
        {
            if (String.IsNullOrEmpty(requestId)) return;
            if (_Leases.TryRemove(requestId, out TenantSlotLease? lease)) lease.Release();
        }

        #endregion

        #region Private-Methods

        private int Expire(SemaphoreSlim slots)
        {
            int freed = 0;
            foreach (KeyValuePair<string, TenantSlotLease> pair in _Leases)
            {
                if (!ReferenceEquals(pair.Value.Slots, slots) || Stopwatch.GetElapsedTime(pair.Value.Started) < LeaseLifetime) continue;
                if (_Leases.TryRemove(pair.Key, out TenantSlotLease? lease))
                {
                    lease.Release();
                    freed++;
                }
            }

            return freed;
        }

        #endregion
    }
}
