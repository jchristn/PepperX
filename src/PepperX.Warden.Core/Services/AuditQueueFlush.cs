namespace PepperX.Warden.Core.Services
{
    using System.Threading.Tasks;

    /// <summary>
    /// Waits until the events are stored that were queued when it started.
    /// </summary>
    internal sealed class AuditQueueFlush
    {
        /// <summary>
        /// Entries and batches that are not stored yet.
        /// </summary>
        internal int Remaining { get; set; } = 0;

        internal AuditQueueFlushSlot Slot { get; }

        internal TaskCompletionSource Done { get; } = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        internal AuditQueueFlush(AuditQueueFlushSlot slot)
        {
            Slot = slot;
        }
    }
}
