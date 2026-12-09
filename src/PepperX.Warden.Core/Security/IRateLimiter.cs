namespace PepperX.Warden.Core.Security
{
    using System;

    /// <summary>
    /// Counts failed authentication attempts per key (W4.10). The shared-store implementation (D11) counts across
    /// replicas; <see cref="InMemoryRateLimiter"/> is the per-process fallback.
    /// </summary>
    public interface IRateLimiter
    {
        /// <summary>
        /// Whether a key is over its limit.
        /// </summary>
        /// <param name="key">Key, such as <c>ip:10.0.0.1</c>.</param>
        /// <param name="retryAfter">Time until the window resets, when limited.</param>
        /// <returns>True when limited.</returns>
        bool IsLimited(string key, out TimeSpan retryAfter);

        /// <summary>
        /// Count a failure.
        /// </summary>
        /// <param name="key">Key.</param>
        void RecordFailure(string key);
    }
}
