namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Threading.Tasks;

    /// <summary>
    /// One caller in a share of the audit queue: a principal, a key or user that was tried, or a client address.
    /// </summary>
    internal sealed class AuditQueueCaller
    {
        internal AuditQueueShare Share { get; }

        internal string Name { get; }

        internal Dictionary<string, AuditQueueEntry> Entries { get; } = new Dictionary<string, AuditQueueEntry>(StringComparer.Ordinal);

        internal Queue<AuditQueueEntry> Ready { get; } = new Queue<AuditQueueEntry>();

        /// <summary>
        /// Events listed one by one since <see cref="WindowStart"/>: denials, and everything else.
        /// </summary>
        internal int[] Details { get; } = new int[2];

        internal long WindowStart { get; set; } = 0;

        /// <summary>
        /// Has no entries and is kept until its window ends, so that it does not get its <see cref="Details"/> again.
        /// </summary>
        internal bool IsIdle { get; set; } = false;

        /// <summary>
        /// Entries of merged events.
        /// </summary>
        internal int Kinds { get; set; } = 0;

        /// <summary>
        /// This caller's part of <see cref="AuditQueueShare.Units"/>.
        /// </summary>
        internal int Units { get; set; } = 0;

        /// <summary>
        /// This caller's part of <see cref="AuditQueueShare.Listed"/>.
        /// </summary>
        internal int Listed { get; set; } = 0;

        /// <summary>
        /// Completed when the caller may go on. Null when it may.
        /// </summary>
        internal TaskCompletionSource? Room { get; set; } = null;

        internal AuditQueueCaller(AuditQueueShare share, string name)
        {
            Share = share;
            Name = name;
        }
    }
}
