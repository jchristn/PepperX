namespace PepperX.Warden.Core.Services
{
    using System;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// A record of the audit queue, with the number of events it stands for. It stays for a while after it was stored, to
    /// collect repeats.
    /// </summary>
    internal sealed class AuditQueueEntry
    {
        internal AuditQueueCaller Caller { get; }

        internal string Key { get; }

        internal AuditQueueEntryKindEnum Kind { get; }

        /// <summary>
        /// Stands for denials or bypasses, which have their own room of the caller.
        /// </summary>
        internal bool IsDenial { get; set; } = false;

        /// <summary>
        /// Not stored yet. Null when everything so far is stored.
        /// </summary>
        internal AuditRecord? Pending { get; set; } = null;

        internal int Units { get; set; } = 0;

        internal long Count { get; set; } = 0;

        internal DateTime LastUtc { get; set; } = DateTime.MinValue;

        /// <summary>
        /// To be stored in the next turns, not at the end of the window.
        /// </summary>
        internal bool IsReady { get; set; } = false;

        /// <summary>
        /// Already in <see cref="AuditQueueCaller.Ready"/>.
        /// </summary>
        internal bool IsQueued { get; set; } = false;

        internal long StoredAt { get; set; } = 0;

        /// <summary>
        /// The running flush of the share that waits for this entry, or null.
        /// </summary>
        internal AuditQueueFlush? Flush { get; set; } = null;

        /// <summary>
        /// The running flush of the whole queue that waits for this entry, or null.
        /// </summary>
        internal AuditQueueFlush? FlushAll { get; set; } = null;

        internal AuditQueueEntry(AuditQueueCaller caller, string key, AuditQueueEntryKindEnum kind)
        {
            Caller = caller;
            Key = key;
            Kind = kind;
        }
    }
}
