namespace PepperX.Warden.Core.Services
{
    using System;

    /// <summary>
    /// Limits of the audit queue. A unit is a record with up to 1,024 characters of text. A longer one counts as several.
    /// </summary>
    public sealed class AuditQueueOptions
    {
        /// <summary>
        /// How long repeats of a stored event are collected before they are stored too.
        /// </summary>
        public TimeSpan Window { get; set; } = TimeSpan.FromSeconds(5);

        /// <summary>
        /// Different denials of one caller that are listed in each window, and as many of its other events. Further ones are
        /// merged by event type and operation.
        /// </summary>
        public int DetailLimit { get; set; } = 100;

        /// <summary>
        /// Merged records of one caller. Beyond them only the event type is kept.
        /// </summary>
        public int KindLimit { get; set; } = 32;

        /// <summary>
        /// Units of one share: a tenant, refused attempts on a tenant's keys, administrators, or everyone without a valid
        /// credential. Beyond it, only callers with less than <see cref="CallerReserve"/> waiting keep details, up to twice as
        /// many units. Script changes and permanent version deletes have the same number again.
        /// </summary>
        public int ShareLimit { get; set; } = 1000;

        /// <summary>
        /// Units of a share that stay free for it whatever the other shares hold.
        /// </summary>
        public int ShareReserve { get; set; } = 100;

        /// <summary>
        /// Units of one caller. With as many units of script changes and permanent version deletes, a caller waits.
        /// </summary>
        public int CallerLimit { get; set; } = 500;

        /// <summary>
        /// Units that a caller may have when its share is full. Nobody with less waits.
        /// </summary>
        public int CallerReserve { get; set; } = 20;

        /// <summary>
        /// Units of all shares. Beyond them, a share keeps details only within its <see cref="ShareReserve"/>.
        /// </summary>
        public int TotalLimit { get; set; } = 20000;

        /// <summary>
        /// Callers of one share with a summary of their own. Further ones are summarized together, by event type and tenant.
        /// </summary>
        public int SummaryLimit { get; set; } = 2000;

        /// <summary>
        /// Records in one batch.
        /// </summary>
        public int BatchSize { get; set; } = 100;

        /// <summary>
        /// Pause before a batch is tried again when the database does not take records.
        /// </summary>
        public TimeSpan RetryPause { get; set; } = TimeSpan.FromSeconds(1);

        /// <summary>
        /// The longest time that a caller waits for room.
        /// </summary>
        public TimeSpan MaxWait { get; set; } = TimeSpan.FromSeconds(5);
    }
}
