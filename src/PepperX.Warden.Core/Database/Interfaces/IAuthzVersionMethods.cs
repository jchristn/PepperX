namespace PepperX.Warden.Core.Database.Interfaces
{
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// The monotonic authorization version counters (<c>authzversion</c>, W5.8). Every identity write increments its
    /// scope's counter in the same transaction; caches key on the counters.
    /// </summary>
    public interface IAuthzVersionMethods
    {
        /// <summary>
        /// Read a counter.
        /// </summary>
        /// <param name="scope">A tenant ID, or <see cref="AuthzScopes.Global"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The counter; 0 before the first write in the scope.</returns>
        Task<long> ReadAsync(string scope, CancellationToken token = default);

        /// <summary>
        /// Increment a counter outside an identity write.
        /// </summary>
        /// <param name="scope">A tenant ID, or <see cref="AuthzScopes.Global"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The new value.</returns>
        Task<long> IncrementAsync(string scope, CancellationToken token = default);

        /// <summary>
        /// Read several counters in as few round trips as possible (the authorization cache polls with this every
        /// second, W5.8).
        /// </summary>
        /// <param name="scopes">Tenant IDs and <see cref="AuthzScopes.Global"/>. Duplicates are ignored.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Every requested scope with its counter; 0 for a scope without writes. Never null.</returns>
        /// <exception cref="System.ArgumentNullException"><paramref name="scopes"/> is null.</exception>
        Task<Dictionary<string, long>> ReadManyAsync(IEnumerable<string> scopes, CancellationToken token = default);
    }
}
