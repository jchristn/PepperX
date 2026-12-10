namespace PepperX.Warden.Core.Security
{
    using System;

    /// <summary>
    /// One key's last answer from the shared store in <see cref="SharedRateLimiter"/>, reused until
    /// <see cref="ReuseUntilUtc"/> or until this replica records a failure for the key.
    /// </summary>
    public sealed class RateCheck
    {
        /// <summary>
        /// When the key stops being limited (UTC), or null when it was not limited.
        /// </summary>
        public DateTime? LimitedUntilUtc { get; }

        /// <summary>
        /// Until when (UTC) the answer may be reused without asking the shared store again.
        /// </summary>
        public DateTime ReuseUntilUtc { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="limitedUntilUtc">When the key stops being limited, or null.</param>
        /// <param name="reuseUntilUtc">Until when the answer may be reused.</param>
        public RateCheck(DateTime? limitedUntilUtc, DateTime reuseUntilUtc)
        {
            LimitedUntilUtc = limitedUntilUtc;
            ReuseUntilUtc = reuseUntilUtc;
        }
    }
}
