namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One share of the audit queue's capacity. See <see cref="AuditQueue"/>.
    /// </summary>
    internal sealed class AuditQueueShare
    {
        internal string Name { get; }

        internal Dictionary<string, AuditQueueCaller> Callers { get; } = new Dictionary<string, AuditQueueCaller>(StringComparer.Ordinal);

        /// <summary>
        /// Callers with ready entries; the first one is next.
        /// </summary>
        internal Queue<AuditQueueCaller> Turns { get; } = new Queue<AuditQueueCaller>();

        /// <summary>
        /// Entries that a search waits for.
        /// </summary>
        internal Queue<AuditQueueEntry> Urgent { get; } = new Queue<AuditQueueEntry>();

        internal AuditQueueFlushSlot Flushes { get; }

        /// <summary>
        /// Units of waiting events with details, without the <see cref="Listed"/> ones.
        /// </summary>
        internal int Units { get; set; } = 0;

        /// <summary>
        /// Units of waiting events of the types that callers wait for.
        /// </summary>
        internal int Listed { get; set; } = 0;

        /// <summary>
        /// Summaries of single callers, waiting or remembered.
        /// </summary>
        internal int Summaries { get; set; } = 0;

        /// <summary>
        /// Stored entries that still collect repeats.
        /// </summary>
        internal int Remembered { get; set; } = 0;

        /// <summary>
        /// Callers without entries that are kept for their number of details.
        /// </summary>
        internal int Idle { get; set; } = 0;

        internal AuditQueueShare(string name)
        {
            Name = name;
            Flushes = new AuditQueueFlushSlot(this);
        }
    }
}
