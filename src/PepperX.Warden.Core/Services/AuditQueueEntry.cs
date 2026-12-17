namespace PepperX.Warden.Core.Services
{
    using System;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// One event of a source and its repeats. <see cref="AuditQueue"/> guards it.
    /// </summary>
    internal sealed class AuditQueueEntry
    {
        internal AuditQueueSource Source { get; }

        internal string Key { get; }

        internal int Units { get; }

        // Not stored yet. Null when everything so far is stored.
        internal AuditRecord? Pending { get; set; } = null;

        internal long Count { get; set; } = 0;

        internal DateTime LastUtc { get; set; } = DateTime.MinValue;

        internal bool IsReady { get; set; } = false;

        internal long StoredAt { get; set; } = 0;

        internal AuditQueueEntry(AuditQueueSource source, string key, int units)
        {
            Source = source;
            Key = key;
            Units = units;
        }
    }
}
