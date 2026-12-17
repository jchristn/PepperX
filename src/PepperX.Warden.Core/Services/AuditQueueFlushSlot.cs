namespace PepperX.Warden.Core.Services
{
    /// <summary>
    /// The flushes of one share, or of the whole queue. At most one runs and one waits to start, and everyone who asks while
    /// one runs shares the next. So searches that give up leave nothing behind, however long the database is away.
    /// </summary>
    internal sealed class AuditQueueFlushSlot
    {
        /// <summary>
        /// Share, or null for the whole queue.
        /// </summary>
        internal AuditQueueShare? Share { get; }

        internal AuditQueueFlush? Running { get; set; } = null;

        internal AuditQueueFlush? Next { get; set; } = null;

        internal AuditQueueFlushSlot(AuditQueueShare? share)
        {
            Share = share;
        }
    }
}
