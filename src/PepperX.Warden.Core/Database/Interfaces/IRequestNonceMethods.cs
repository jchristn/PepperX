namespace PepperX.Warden.Core.Database.Interfaces
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Signed-request nonces (<c>requestnonces</c>, W4.7). The unique index on tenant, access key, and nonce makes a
    /// replay fail on every replica sharing the database.
    /// </summary>
    public interface IRequestNonceMethods
    {
        /// <summary>
        /// Record a nonce once.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="accessKey">Access key.</param>
        /// <param name="nonce">Nonce.</param>
        /// <param name="expiresUtc">When the nonce may be forgotten.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when recorded; false when it was already recorded (a replay).</returns>
        Task<bool> TryRecordAsync(string tenantId, string accessKey, string nonce, DateTime expiresUtc, CancellationToken token = default);

        /// <summary>
        /// Delete nonces that expired before a time.
        /// </summary>
        /// <param name="beforeUtc">Cutoff (UTC).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        Task PruneAsync(DateTime beforeUtc, CancellationToken token = default);
    }
}
