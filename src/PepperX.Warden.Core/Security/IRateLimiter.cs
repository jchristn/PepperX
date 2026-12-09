namespace PepperX.Warden.Core.Security
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Counts failed authentication attempts per key (W4.10). <see cref="SharedRateLimiter"/> counts across replicas
    /// in the shared store (D11); <see cref="InMemoryRateLimiter"/> counts per process and is its fallback.
    /// </summary>
    public interface IRateLimiter
    {
        /// <summary>
        /// Whether a key is over its limit.
        /// </summary>
        /// <param name="key">Key, such as <c>ip:10.0.0.1</c>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Null when not limited; otherwise the time until the window resets.</returns>
        Task<TimeSpan?> CheckAsync(string key, CancellationToken token = default);

        /// <summary>
        /// Count a failure.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        Task RecordFailureAsync(string key, CancellationToken token = default);
    }
}
