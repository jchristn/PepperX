namespace PepperX.Warden.Core.Database.Interfaces
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// Leases (<c>leases</c>, W14.3), shared by every replica on the database. System methods.
    /// </summary>
    public interface ILeaseMethods
    {
        /// <summary>
        /// Take or renew a lease: succeeds when nobody holds it, the holder is <paramref name="holder"/>, or the
        /// current lease expired before <paramref name="nowUtc"/>.
        /// </summary>
        /// <param name="name">Lease name.</param>
        /// <param name="holder">Replica ID.</param>
        /// <param name="nowUtc">Current time (UTC).</param>
        /// <param name="expiresUtc">New expiry (UTC).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when <paramref name="holder"/> holds the lease afterwards.</returns>
        Task<bool> TryAcquireAsync(string name, string holder, DateTime nowUtc, DateTime expiresUtc, CancellationToken token = default);

        /// <summary>
        /// Give a lease up, if held by <paramref name="holder"/>.
        /// </summary>
        /// <param name="name">Lease name.</param>
        /// <param name="holder">Replica ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        Task ReleaseAsync(string name, string holder, CancellationToken token = default);

        /// <summary>
        /// Read a lease.
        /// </summary>
        /// <param name="name">Lease name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The lease, or null.</returns>
        Task<Lease?> ReadAsync(string name, CancellationToken token = default);

        /// <summary>
        /// List the leases whose names start with a prefix, expired ones included, ordered by name.
        /// </summary>
        /// <param name="prefix">Name prefix; empty lists every lease. May not contain <c>%</c>, <c>_</c>, <c>[</c>, or <c>\</c>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The leases. Never null.</returns>
        /// <exception cref="ArgumentException"><paramref name="prefix"/> contains a pattern character.</exception>
        Task<List<Lease>> ListAsync(string prefix, CancellationToken token = default);
    }
}
