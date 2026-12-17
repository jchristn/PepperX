namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Threading.Tasks;

    /// <summary>
    /// The events of one caller: a principal, or an address without one. <see cref="AuditQueue"/> guards it.
    /// </summary>
    internal sealed class AuditQueueCaller
    {
        internal string Name { get; }

        internal bool IsAnonymous { get; }

        internal Dictionary<string, AuditQueueEntry> Entries { get; } = new Dictionary<string, AuditQueueEntry>(StringComparer.Ordinal);

        internal Queue<AuditQueueEntry> Ready { get; } = new Queue<AuditQueueEntry>();

        // Entries listed one by one since WindowStart: denials, and everything else.
        internal int[] Details { get; } = new int[2];

        internal long WindowStart { get; set; } = 0;

        internal int Kinds { get; set; } = 0;

        // Units of events that are never merged with different ones.
        internal int Listed { get; set; } = 0;

        // Completed when the caller may go on. Null when it may.
        internal TaskCompletionSource? Room { get; set; } = null;

        internal AuditQueueCaller(string name, bool isAnonymous)
        {
            Name = name;
            IsAnonymous = isAnonymous;
        }
    }
}
