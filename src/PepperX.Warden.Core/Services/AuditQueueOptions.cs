namespace PepperX.Warden.Core.Services
{
    using System;

    /// <summary>
    /// Limits of <see cref="AuditQueue"/>. A unit is a record, and one more for each 1,024 characters of its text.
    /// </summary>
    public sealed class AuditQueueOptions
    {
        /// <summary>
        /// How long repeats of a stored event are collected before they are stored as one record. Default 5 seconds.
        /// </summary>
        public TimeSpan Window { get; set; } = TimeSpan.FromSeconds(5);

        /// <summary>
        /// Different denials, and apart from them different other events, that one caller gets listed one by one per
        /// <see cref="Window"/>. Further ones are merged by kind of event and operation. Default 100.
        /// </summary>
        public int DetailLimit { get; set; } = 100;

        /// <summary>
        /// Merged kinds per caller. Beyond them only the event type is left. Default 32.
        /// </summary>
        public int KindLimit { get; set; } = 32;

        /// <summary>
        /// Units of events that are never merged with different ones (script changes, permanent version deletes) that one
        /// caller may have waiting before it has to wait itself. Default 1,000.
        /// </summary>
        public int ListedLimit { get; set; } = 1000;

        /// <summary>
        /// The part of <see cref="ListedLimit"/> that a caller has even when all callers together are over
        /// <see cref="TotalLimit"/>. Default 20.
        /// </summary>
        public int ReservedShare { get; set; } = 20;

        /// <summary>
        /// Waiting units of authenticated callers, once for events that are never merged and once for the others. Beyond it
        /// only the event type is left for each caller. Default 20,000.
        /// </summary>
        public int TotalLimit { get; set; } = 20000;

        /// <summary>
        /// Waiting units of callers that are not authenticated, and the number of their addresses that are told apart.
        /// Default 5,000.
        /// </summary>
        public int AnonymousLimit { get; set; } = 5000;

        /// <summary>
        /// Records stored in one transaction. Default 100.
        /// </summary>
        public int BatchSize { get; set; } = 100;

        /// <summary>
        /// Pause before the next try when the database does not answer. Default 1 second.
        /// </summary>
        public TimeSpan RetryPause { get; set; } = TimeSpan.FromSeconds(1);

        /// <summary>
        /// Longest time that a caller waits. Default 5 seconds.
        /// </summary>
        public TimeSpan MaxWait { get; set; } = TimeSpan.FromSeconds(5);
    }
}
