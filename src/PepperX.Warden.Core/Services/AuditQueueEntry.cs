namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Collections.Generic;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// One event of a caller and its repeats. <see cref="AuditQueue"/> guards it.
    /// </summary>
    internal sealed class AuditQueueEntry
    {
        internal AuditQueueCaller Caller { get; }

        internal string Key { get; }

        internal AuditQueueEntryKindEnum Kind { get; }

        // Only the event type and the caller are kept.
        internal bool IsTypeOnly { get; }

        // Not stored yet. Null when everything so far is stored.
        internal AuditRecord? Pending { get; set; } = null;

        internal int Units { get; set; } = 0;

        internal long Count { get; set; } = 0;

        internal DateTime LastUtc { get; set; } = DateTime.MinValue;

        internal bool IsReady { get; set; } = false;

        internal long StoredAt { get; set; } = 0;

        internal List<AuditQueueFlush>? Flushes { get; set; } = null;

        internal AuditQueueEntry(AuditQueueCaller caller, string key, AuditQueueEntryKindEnum kind, bool isTypeOnly)
        {
            Caller = caller;
            Key = key;
            Kind = kind;
            IsTypeOnly = isTypeOnly;
        }
    }
}
