namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Collections.Generic;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// The refusals of one caller, and its throttle (<see cref="CallerThrottle"/>). Guarded by its own lock.
    /// </summary>
    internal sealed class CallerThrottleEntry
    {
        /// <summary>
        /// Start of the window in which refusals are counted.
        /// </summary>
        internal DateTime WindowStartUtc { get; set; } = DateTime.MinValue;

        /// <summary>
        /// Refusals counted in the window.
        /// </summary>
        internal int Refusals { get; set; } = 0;

        /// <summary>
        /// Whether the caller is throttled.
        /// </summary>
        internal bool Throttled { get; set; } = false;

        /// <summary>
        /// Whether the entry was forgotten, so that nothing more may be counted on it.
        /// </summary>
        internal bool Removed { get; set; } = false;

        /// <summary>
        /// End of the throttle.
        /// </summary>
        internal DateTime UntilUtc { get; set; } = DateTime.MinValue;

        /// <summary>
        /// Requests refused without evaluation since the last throttle record.
        /// </summary>
        internal long Skipped { get; set; } = 0;

        /// <summary>
        /// Time of the first of them.
        /// </summary>
        internal DateTime FirstUtc { get; set; } = DateTime.MinValue;

        /// <summary>
        /// Time of the last of them.
        /// </summary>
        internal DateTime LastUtc { get; set; } = DateTime.MinValue;

        /// <summary>
        /// Their request types, up to a few.
        /// </summary>
        internal SortedSet<string> Types { get; } = new SortedSet<string>(StringComparer.Ordinal);

        /// <summary>
        /// The first of them, for the caller's fields in the throttle record.
        /// </summary>
        internal AuditRecord? Sample { get; set; } = null;
    }
}
