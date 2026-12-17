namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Threading.Tasks;

    /// <summary>
    /// The events of one tenant, or of one address when the tenant is not known. <see cref="AuditQueue"/> guards it.
    /// </summary>
    internal sealed class AuditQueueSource
    {
        internal string Name { get; }

        internal Dictionary<string, AuditQueueEntry> Entries { get; } = new Dictionary<string, AuditQueueEntry>(StringComparer.Ordinal);

        internal Queue<AuditQueueEntry> Ready { get; } = new Queue<AuditQueueEntry>();

        internal int Units { get; set; } = 0;

        // Completed when the source is below its limit again. Null when nobody waits.
        internal TaskCompletionSource? Room { get; set; } = null;

        internal AuditQueueSource(string name)
        {
            Name = name;
        }
    }
}
