namespace PepperX.Warden.Core.Services
{
    using System;

    /// <summary>
    /// When a caller is throttled after too many refusals (<see cref="AuditService"/>).
    /// </summary>
    public sealed class CallerThrottleOptions
    {
        /// <summary>
        /// Refusals of one caller within <see cref="Window"/> that it may have; one more throttles it. 0 turns the throttle
        /// off. Default 100.
        /// </summary>
        public int Refusals { get; set; } = 100;

        /// <summary>
        /// Time, from a caller's first counted refusal, in which its refusals are counted. Default 5 seconds.
        /// </summary>
        public TimeSpan Window { get; set; } = TimeSpan.FromSeconds(5);

        /// <summary>
        /// How long a caller stays throttled after it was throttled, and after each of its requests while it is.
        /// Default 5 seconds.
        /// </summary>
        public TimeSpan Period { get; set; } = TimeSpan.FromSeconds(5);

        /// <summary>
        /// Longest time a throttle record covers: a caller throttled for longer gets one record for each. Default 60
        /// seconds.
        /// </summary>
        public TimeSpan RecordInterval { get; set; } = TimeSpan.FromSeconds(60);

        /// <summary>
        /// Most callers counted at once on a replica; a caller beyond them is not counted. Default 100,000.
        /// </summary>
        public int MaxCallers { get; set; } = 100000;
    }
}
