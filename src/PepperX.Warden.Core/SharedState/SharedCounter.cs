namespace PepperX.Warden.Core.SharedState
{
    using System;

    /// <summary>
    /// A shared counter's value and remaining lifetime.
    /// </summary>
    public class SharedCounter
    {
        /// <summary>
        /// Count; 0 when absent.
        /// </summary>
        public long Count { get; set; } = 0;

        /// <summary>
        /// Remaining lifetime, or null when absent or without expiry.
        /// </summary>
        public TimeSpan? TimeToLive { get; set; } = null;
    }
}
