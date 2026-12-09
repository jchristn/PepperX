namespace PepperX.Warden.Core.Database.Interfaces
{
    using System;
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
    }
}
