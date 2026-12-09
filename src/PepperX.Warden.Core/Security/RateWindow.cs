namespace PepperX.Warden.Core.Security
{
    using System;

    /// <summary>
    /// One key's window in <see cref="InMemoryRateLimiter"/>. Guarded by locking the instance.
    /// </summary>
    public class RateWindow
    {
        /// <summary>
        /// Window start (UTC).
        /// </summary>
        public DateTime StartUtc { get; set; }

        /// <summary>
        /// Failures in the window.
        /// </summary>
        public int Count { get; set; } = 0;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="startUtc">Window start.</param>
        public RateWindow(DateTime startUtc)
        {
            StartUtc = startUtc;
        }
    }
}
