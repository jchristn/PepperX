namespace PepperX.Warden.Server.DataPlane
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// The share of one tenant in the requests that Warden sends to its nodes at once: <c>Backend.TenantShare</c>, by
    /// default half of a node's <c>Backend.MaxParallelRequests</c>, at least one (<see cref="ShareOf"/>). A tenant that
    /// holds its share, for example with downloads that its clients read slowly, cannot take the rest of a node from other
    /// tenants. A slot is held for as long as its request, however long that is: until Switchboard reports the request
    /// finished, or, should that report be lost, until its listener is seen with no such request (<see cref="EndLost"/>).
    /// Thread-safe.
    /// </summary>
    internal sealed class TenantSlots
    {
        #region Internal-Members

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
        /// <param name="share">Requests one tenant may have under way at once (<see cref="ShareOf"/>).</param>
        /// <exception cref="ArgumentOutOfRangeException">The number is less than 1.</exception>
        internal TenantSlots(int share)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(share, 1);
            Share = share;
        }

        /// <summary>
        /// The share of one tenant from the setting: 0 for no limit, a fraction below 1 of
        /// <paramref name="maxParallelRequests"/> (at least one request), or a number of requests from 1 up.
        /// </summary>
        /// <param name="tenantShare"><c>Backend.TenantShare</c>.</param>
        /// <param name="maxParallelRequests"><c>Backend.MaxParallelRequests</c>.</param>
        /// <returns>Requests one tenant may have under way at once, or null for no limit.</returns>
        internal static int? ShareOf(double tenantShare, int maxParallelRequests)
        {
            if (tenantShare <= 0) return null;
            if (tenantShare < 1) return Math.Max(1, (int)Math.Floor(maxParallelRequests * tenantShare));
            return (int)Math.Floor(tenantShare);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Register a request before anything else is done for it, so that the report of its end is seen even when it
        /// comes before the request takes a slot.
        /// </summary>
        /// <param name="requestId">Switchboard's request ID, which its completion report names.</param>
        /// <param name="listenerId">The listener that received the request.</param>
        internal void Begin(string requestId, string listenerId)
        {
            ArgumentException.ThrowIfNullOrEmpty(requestId);
            ArgumentNullException.ThrowIfNull(listenerId);
            _Leases.TryAdd(requestId, new TenantSlotLease(listenerId));
        }

        /// <summary>
        /// End the requests whose completion report was lost: Switchboard drops reports when its queue is full. When a
        /// listener serves only the calling request, every other one that it received before has ended, whatever was
        /// reported. Nothing else says that a request without a report has ended, so while the listener serves others too,
        /// nothing is done.
        /// </summary>
        /// <param name="requestId">The calling request, which is being decided on.</param>
        /// <param name="listenerId">The listener that received it.</param>
        /// <param name="inFlight">How many requests a listener serves now, the calling one included.</param>
        /// <param name="token">The calling request's token, cancelled before Switchboard goes on without its decision.</param>
        internal void EndLost(string requestId, string listenerId, Func<string, int> inFlight, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(inFlight);
            if (inFlight(listenerId) != 1) return;
            List<string>? others = null;
            foreach (KeyValuePair<string, TenantSlotLease> pair in _Leases)
            {
                if (String.Equals(pair.Key, requestId, StringComparison.Ordinal) || !String.Equals(pair.Value.ListenerId, listenerId, StringComparison.Ordinal)) continue;
                others ??= new List<string>();
                others.Add(pair.Key);
            }

            // Asked again, because one of the others may have arrived since; and the one request served is the calling one
            // only while its decision is awaited.
            if (others == null || inFlight(listenerId) != 1 || token.IsCancellationRequested) return;
            foreach (string other in others) Exit(other);
        }

        /// <summary>
        /// Take a slot of the tenant for a request, waiting for one of its own requests to end for at most
        /// <paramref name="wait"/>. A request that holds a slot keeps it, and one that has ended gets none.
        /// </summary>
        /// <param name="tenantId">Tenant, or the empty string for a principal without one.</param>
        /// <param name="requestId">The request, registered with <see cref="Begin"/>.</param>
        /// <param name="wait">The longest wait.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the request has a slot.</returns>
        internal async Task<bool> EnterAsync(string tenantId, string requestId, TimeSpan wait, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(tenantId);
            ArgumentException.ThrowIfNullOrEmpty(requestId);
            if (!_Leases.TryGetValue(requestId, out TenantSlotLease? lease)) return false;
            if (lease.Slots != null) return true;
            SemaphoreSlim slots = _Tenants.GetOrAdd(tenantId, _ => new SemaphoreSlim(Share, Share));
            if (!await slots.WaitAsync(wait, token).ConfigureAwait(false)) return false;
            if (lease.TryHold(slots)) return true;
            slots.Release();
            return lease.Slots != null;
        }

        /// <summary>
        /// A request ended: its slot, if it has one, is free again, and it gets none later.
        /// </summary>
        /// <param name="requestId">Switchboard's request ID.</param>
        internal void Exit(string? requestId)
        {
            if (String.IsNullOrEmpty(requestId)) return;
            if (_Leases.TryRemove(requestId, out TenantSlotLease? lease)) lease.End();
        }

        #endregion
    }
}
