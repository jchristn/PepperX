namespace PepperX.Core.Memory
{
    using System;

    /// <summary>
    /// The clock Memory mode reads for expiry, the LRU clock, and the LFU decay. Injectable so tests can move
    /// time without waiting. Implementations must be thread-safe.
    /// </summary>
    public interface IMemoryClock
    {
        /// <summary>
        /// The current UTC time.
        /// </summary>
        DateTime UtcNow { get; }

        /// <summary>
        /// The current UTC time in milliseconds since the Unix epoch.
        /// </summary>
        long UnixTimeMilliseconds { get; }
    }
}
